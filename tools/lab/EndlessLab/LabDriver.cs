using System.Globalization;
using EndlessMode;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.AutoSlay;
using MegaCrit.Sts2.Core.AutoSlay.Handlers.Rooms;
using MegaCrit.Sts2.Core.AutoSlay.Navigation;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace EndlessLab;

/// <summary>
/// Plays endless runs unattended with the game's own AutoSlay bot. Inactive unless ENDLESS_LAB=1.
/// <list type="bullet">
/// <item>Starts AutoSlay once the main menu is up (release builds gate the --autoslay flag).</item>
/// <item>Optionally starts the run as loop N (ENDLESS_LAB_START_LOOP) to exercise scaling and loop relics.</item>
/// <item>At the Architect, picks "Enter Endless Mode" until ENDLESS_LAB_MAX_LOOPS loops are done, then quits 0.</item>
/// <item>Hides the Architect room from AutoSlay so it treats the loop like an act change and keeps playing.</item>
/// </list>
/// Every line it logs starts with [EndlessLab]; LAB-FAIL lines are test failures.
/// </summary>
[ModInitializer(nameof(Init))]
public static class LabDriver
{
	private static readonly bool On = System.Environment.GetEnvironmentVariable("ENDLESS_LAB") == "1";
	private static readonly int MaxLoops = EnvInt("ENDLESS_LAB_MAX_LOOPS", 2);
	private static readonly int StartLoop = EnvInt("ENDLESS_LAB_START_LOOP", 0);
	private static readonly int Spear = EnvInt("ENDLESS_LAB_SPEAR", 50);
	private static readonly int Shield = EnvInt("ENDLESS_LAB_SHIELD", 75);
	private static readonly string Seed = System.Environment.GetEnvironmentVariable("ENDLESS_LAB_SEED") ?? "ENDLESSLAB1";
	private static readonly string? Role = System.Environment.GetEnvironmentVariable("ENDLESS_LAB_ROLE");
	private static bool IsMp => !string.IsNullOrEmpty(Role);
	private static readonly HashSet<int> ArchitectLoopsHandled = new();
	private static bool _injected;
	private static bool _subscribed;
	private static int _combats;

	public static void Init()
	{
		if (!On)
		{
			Log.Info("[EndlessLab] inactive (ENDLESS_LAB != 1)");
			return;
		}

		Harmony harmony = new("EndlessLab");
		harmony.Patch(AccessTools.Method(typeof(EventModel), "SetEventState"), postfix: new HarmonyMethod(typeof(LabDriver), nameof(AfterSetEventState)));
		if (IsMp)
		{
			Log.Info($"[EndlessLab] active (multiplayer {Role}) coreReady={ModEntry.CoreReady}");
			harmony.Patch(AccessTools.Method(typeof(Creature), nameof(Creature.SetMaxHpInternal)), postfix: new HarmonyMethod(typeof(LabDriver), nameof(AfterSetMaxHp)));
			MpDriver.Start(Role!);
			return;
		}

		harmony.Patch(AccessTools.PropertyGetter(typeof(EventRoom), nameof(EventRoom.RoomType)), postfix: new HarmonyMethod(typeof(LabDriver), nameof(HideArchitectRoomType)));
		harmony.Patch(AccessTools.Method(typeof(MapNavigator), nameof(MapNavigator.WaitForNextActAsync)), prefix: new HarmonyMethod(typeof(LabDriver), nameof(WaitForNextAct)));
		harmony.Patch(AccessTools.Method(typeof(RunManager), nameof(RunManager.Launch)), postfix: new HarmonyMethod(typeof(LabDriver), nameof(AfterLaunch)));
		Log.Info($"[EndlessLab] active: seed={Seed} startLoop={StartLoop} maxLoops={MaxLoops} spear={Spear} shield={Shield} coreReady={ModEntry.CoreReady}");
		if (!ModEntry.CoreReady)
		{
			Log.Error("[EndlessLab] LAB-FAIL EndlessMode core is not ready");
		}

		TaskHelper.RunSafely(StartAutoSlayWhenMenuIsUp());
	}

	private static int EnvInt(string name, int fallback) =>
		int.TryParse(System.Environment.GetEnvironmentVariable(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : fallback;

	private static async Task StartAutoSlayWhenMenuIsUp()
	{
		for (int i = 0; i < 600; i++)
		{
			await Frames.Wait(15);
			Node? root = (Engine.GetMainLoop() as SceneTree)?.Root;
			if (root?.GetNodeOrNull<Control>("/root/Game/RootSceneContainer/MainMenu")?.IsVisibleInTree() == true)
			{
				Log.Info("[EndlessLab] main menu up, starting AutoSlay");
				new AutoSlayer().Start(Seed, null, System.Environment.GetEnvironmentVariable("ENDLESS_LAB_AUTOSLAY_LOG"), false);
				return;
			}
		}

		Log.Error("[EndlessLab] LAB-FAIL main menu never appeared");
	}

	private static void AfterLaunch()
	{
		_injected = false;
		_combats = 0;
		ArchitectLoopsHandled.Clear();
		if (!_subscribed)
		{
			_subscribed = true;
			RunManager.Instance.RoomEntered += OnRoomEntered;
		}
	}

	private static RunState? State => RunManager.Instance.DebugOnlyGetState();

	private static void OnRoomEntered()
	{
		try
		{
			if (State is not { } state || state.CurrentRoom is not { } room)
			{
				return;
			}

			if (room is CombatRoom combatRoom)
			{
				_combats++;
				TaskHelper.RunSafely(LogCombatAfterSetup(state, combatRoom, _combats));
				if (StartLoop > 0 && !_injected)
				{
					_injected = true;
					TaskHelper.RunSafely(InjectLoop(state));
				}
			}
		}
		catch (Exception ex)
		{
			Log.Error($"[EndlessLab] LAB-FAIL room hook: {ex}");
		}
	}

	/// <summary>Pretend the run is already in loop N: modifier plus the relics loops 1..N grant.</summary>
	private static async Task InjectLoop(RunState state)
	{
		EndlessRunModifier modifier = (EndlessRunModifier)ModelDb.Modifier<EndlessRunModifier>().ToMutable();
		modifier.Loop = StartLoop;
		modifier.SpearPercent = Spear;
		modifier.ShieldPercent = Shield;
		modifier.OriginalSeed = state.Rng.StringSeed;
		state.AddModifierDebug(modifier);
		modifier.OnRunCreated(state);
		EndlessSettings settings = new(Spear, Shield, EndlessSettings.AllRewardFlags);
		foreach (Player player in state.Players)
		{
			for (int loop = 1; loop <= StartLoop; loop++)
			{
				await LoopRewards.GrantAsync(player, loop, settings);
			}
		}

		Log.Info($"[EndlessLab] injected loop {StartLoop}: relics=[{RelicSummary(state)}]");
	}

	private static async Task LogCombatAfterSetup(RunState state, CombatRoom room, int index)
	{
		await Frames.Wait(45);
		if (CombatManager.Instance.DebugOnlyGetState() is not { } combat)
		{
			return;
		}

		EndlessRunModifier? modifier = EndlessLoop.GetModifier(state);
		string enemies = string.Join(", ", combat.Enemies.Select(e => $"{e.Monster?.Id.Entry ?? "?"} {e.CurrentHp}/{e.MaxHp}"));
		Log.Info($"[EndlessLab] combat #{index} loop={modifier?.Loop ?? 0} act={state.CurrentActIndex} floor={state.ActFloor} {room.RoomType} hpx={modifier?.ToughnessMultiplier ?? 1m} dmgx={modifier?.DamageMultiplier ?? 1m} enemies=[{enemies}]");
	}

	// ---- Architect -------------------------------------------------------------------------------------------------

	private static void AfterSetEventState(EventModel __instance)
	{
		try
		{
			if (__instance is not TheArchitect || __instance.Owner is not { } owner || !LocalContext.IsMe(owner) || __instance.IsFinished || State is not { } state)
			{
				return;
			}

			int loops = EndlessLoop.CompletedLoops(state);
			if (ArchitectLoopsHandled.Contains(loops))
			{
				return;
			}

			EventOption? enter = __instance.CurrentOptions.FirstOrDefault(o => o.TextKey == "ENDLESS_MODE.enter");
			if (enter == null)
			{
				Log.Error($"[EndlessLab] LAB-FAIL Architect page without the endless option (loops={loops}, options=[{string.Join(", ", __instance.CurrentOptions.Select(o => o.TextKey))}])");
				return;
			}

			ArchitectLoopsHandled.Add(loops);
			if (IsMp)
			{
				MpDriver.OnArchitectPage(enter, state, loops);
				TaskHelper.RunSafely(WatchLoopStart(state, loops));
				return;
			}

			if (loops >= MaxLoops)
			{
				Log.Info($"[EndlessLab] LAB-DONE reached the Architect after {loops} loops; relics=[{RelicSummary(state)}]");
				TaskHelper.RunSafely(QuitSoon(0));
				return;
			}

			Log.Info($"[EndlessLab] Architect reached at loop {loops}, choosing endless (options=[{string.Join(", ", __instance.CurrentOptions.Select(o => o.TextKey))}])");
			TaskHelper.RunSafely(ChooseSoon(enter, state, loops));
		}
		catch (Exception ex)
		{
			Log.Error($"[EndlessLab] LAB-FAIL architect hook: {ex}");
		}
	}

	private static async Task ChooseSoon(EventOption option, RunState state, int loopsBefore)
	{
		await Frames.Wait(30);
		await option.Chosen();
		await WatchLoopStart(state, loopsBefore);
	}

	private static async Task WatchLoopStart(RunState state, int loopsBefore)
	{
		for (int i = 0; i < 1500; i++)
		{
			await Frames.Wait(5);
			if (!EndlessLoop.IsTransitioning && EndlessLoop.CompletedLoops(state) == loopsBefore + 1 && state.CurrentRoom is { IsVictoryRoom: false })
			{
				LogLoopState(state);
				return;
			}
		}

		Log.Error($"[EndlessLab]{(IsMp ? $"[{Role}]" : "")} LAB-FAIL loop {loopsBefore + 1} did not start (transitioning={EndlessLoop.IsTransitioning}, loops={EndlessLoop.CompletedLoops(state)}, room={state.CurrentRoom?.GetType().Name})");
		await QuitSoon(3);
	}

	private static void LogLoopState(RunState state)
	{
		EndlessRunModifier? m = EndlessLoop.GetModifier(state);
		Player p = state.Players[0];
		string bag = string.Join(" ", new[] { RelicRarity.Common, RelicRarity.Uncommon, RelicRarity.Rare, RelicRarity.Shop }
			.Select(r => $"{r}={(p.RelicGrabBag.ToSerializable().RelicIdLists.TryGetValue(r, out var l) ? l.Count : 0)}"));
		Log.Info($"[EndlessLab]{(IsMp ? $"[{Role}]" : "")} LOOP-STARTED loop={m?.Loop} seed={state.Rng.StringSeed} original={m?.OriginalSeed} act={state.CurrentActIndex} " +
			$"acts=[{string.Join(",", state.Acts.Select(a => a.Id.Entry))}] room={state.CurrentRoom?.GetType().Name} neow={state.ExtraFields.StartedWithNeow} " +
			$"totalFloor={state.TotalFloor} floorsBefore={m?.FloorsBeforeLoop} winTime={RunManager.Instance.WinTime} players=[{string.Join("; ", state.Players.Select(x => $"{x.NetId} hp={x.Creature.CurrentHp}/{x.Creature.MaxHp} deck={x.Deck.Cards.Count} relics={x.Relics.Count} gold={x.Gold}"))}] bag[{bag}] relics=[{RelicSummary(state)}]");
	}

	private static string RelicSummary(RunState state) =>
		string.Join(", ", state.Players[0].Relics.Where(r => r is EndlessRelicBase).Select(r => $"{r.Id.Entry}x{r.StackCount}"));

	private static async Task QuitSoon(int code)
	{
		await Frames.Wait(30);
		Quit(code);
	}

	/// <summary>Same shutdown as AutoSlay's QuitGame: a bare Quit with cached text paragraphs alive hangs on exit.</summary>
	internal static void Quit(int code)
	{
		Log.Info($"[EndlessLab] quitting with exit code {code}");
		MegaCrit.Sts2.addons.mega_text.MegaLabel.DisposeCachedParagraph();
		MegaCrit.Sts2.addons.mega_text.MegaRichTextLabel.DisposeCachedParagraph();
		MegaCrit.Sts2.Core.Localization.Fonts.FontManager.ClearCache();
		NGame.Instance?.GetTree().Quit(code);
	}

	/// <summary>Every enemy max HP change, logged the moment it happens, so both peers' sequences can be compared.</summary>
	private static void AfterSetMaxHp(Creature __instance)
	{
		if (__instance.Side == MegaCrit.Sts2.Core.Combat.CombatSide.Enemy)
		{
			MpDriver.Info($"MAXHP {__instance.Monster?.Id.Entry ?? "?"} {__instance.MaxHp}");
		}
	}

	/// <summary>Keep AutoSlay from taking the victory branch while the lab still wants to loop.</summary>
	private static void HideArchitectRoomType(EventRoom __instance, ref RoomType __result)
	{
		if (__instance.IsVictoryRoom && State is { } state && EndlessLoop.CompletedLoops(state) < MaxLoops)
		{
			__result = RoomType.Unassigned;
		}
	}

	/// <summary>Vanilla AutoSlay waits for an empty visited-coords list; a loop can open on an ancient instead.</summary>
	private static bool WaitForNextAct(RunState runState, CancellationToken ct, ref Task __result)
	{
		__result = WaitForNextActAsync(runState, ct);
		return false;
	}

	private static async Task WaitForNextActAsync(RunState runState, CancellationToken ct)
	{
		DateTime deadline = DateTime.UtcNow.AddSeconds(90);
		while (true)
		{
			ct.ThrowIfCancellationRequested();
			AbstractRoom? room = runState.CurrentRoom;
			bool settled = !EndlessLoop.IsTransitioning && room != null && !room.IsVictoryRoom;
			if (settled && (runState.VisitedMapCoords.Count == 0 || room is EventRoom { CanonicalEvent: AncientEventModel }))
			{
				break;
			}

			if (DateTime.UtcNow > deadline)
			{
				Log.Error($"[EndlessLab] LAB-FAIL next act never settled (room={room?.GetType().Name}, visited={runState.VisitedMapCoords.Count}, transitioning={EndlessLoop.IsTransitioning})");
				throw new TimeoutException("next act never settled");
			}

			await Task.Delay(100, ct);
		}

		if (runState.CurrentRoom is EventRoom { CanonicalEvent: AncientEventModel } && NMapScreen.Instance?.IsOpen != true)
		{
			Log.Info("[EndlessLab] loop opened on an ancient, playing it");
			await new EventRoomHandler().HandleAsync(new Rng(StringHelper.GetDeterministicHashCode(Seed + runState.TotalFloor)), ct);
		}
	}
}
