using System.Globalization;
using System.Reflection;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Rngs;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Saves;

namespace EndlessMode;

/// <summary>
/// Starts the next endless loop. Every step is deterministic given the synchronized run state and the settings
/// snapshot, so all peers in a multiplayer game produce the same result without exchanging anything else.
/// </summary>
internal static class EndlessLoop
{
	private const string SeedAlphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
	private const string HextechModifierTypeName = "HextechRunes.HextechMayhemModifier";

	private static readonly FieldInfo? MapPointHistoryField = Reflect.Field(typeof(RunState), "_mapPointHistory");
	private static readonly FieldInfo? VisitedEventIdsField = Reflect.Field(typeof(RunState), "_visitedEventIds");
	private static readonly MethodInfo? ActsSetter = Reflect.PropertySetter(typeof(RunState), nameof(RunState.Acts));
	private static readonly FieldInfo? RngStringSeedField = Reflect.Field(typeof(RunRngSet), "<StringSeed>k__BackingField");
	private static readonly FieldInfo? RngSeedField = Reflect.Field(typeof(RunRngSet), "<Seed>k__BackingField");
	private static readonly FieldInfo? ActChangeGuardField = Reflect.Field(typeof(ActChangeSynchronizer), "_lastTransitioningActIndex");
	private static readonly FieldInfo? ActChangeReadyField = Reflect.Field(typeof(ActChangeSynchronizer), "_readyPlayers");

	/// <summary>Names the game members this mod needs but could not find (a game update renamed them), or null.</summary>
	public static string? MissingMembers()
	{
		List<string> missing = new();
		if (MapPointHistoryField == null) missing.Add("RunState._mapPointHistory");
		if (VisitedEventIdsField == null) missing.Add("RunState._visitedEventIds");
		if (ActsSetter == null) missing.Add("RunState.Acts setter");
		if (RngStringSeedField == null || RngSeedField == null) missing.Add("RunRngSet seed fields");
		if (ActChangeGuardField == null || ActChangeReadyField == null) missing.Add("ActChangeSynchronizer fields");
		return missing.Count == 0 ? null : string.Join(", ", missing);
	}

	private static RunState? _runningFor;

	public static bool IsTransitioning => _runningFor != null;

	public static EndlessRunModifier? GetModifier(IRunState? runState)
	{
		if (runState == null)
		{
			return null;
		}

		foreach (ModifierModel modifier in runState.Modifiers)
		{
			if (modifier is EndlessRunModifier endless)
			{
				return endless;
			}
		}

		return null;
	}

	public static int CompletedLoops(IRunState? runState) => GetModifier(runState)?.Loop ?? 0;

	/// <summary>Whether this run may continue into endless mode at all.</summary>
	public static bool IsAvailable(RunState state)
	{
		// Blitz is built around a fixed short climb (its maps and rewards are tied to act indices), so endless
		// is not offered there, matching the original mod.
		return ModEntry.CoreReady && state.GameMode != GameMode.Blitz && state.Players.Count > 0;
	}

	/// <summary>Begins the transition once, after the event option that triggered it has finished.</summary>
	public static void Begin(RunState state, EndlessSettings settings)
	{
		if (_runningFor != null)
		{
			Log.Warn($"[{ModInfo.Id}] Ignored a second endless transition request while one is running.");
			return;
		}

		_runningFor = state;
		TaskHelper.RunSafely(RunAsync(state, settings.Normalized()));
	}

	public static void ResetForNewRun()
	{
		_runningFor = null;
		ArchitectFlow.Reset();
	}

	private static async Task RunAsync(RunState state, EndlessSettings settings)
	{
		try
		{
			// Let the event option's own task (and the event synchronizer bookkeeping) finish first.
			await Frames.Wait(1);
			RunManager manager = RunManager.Instance;
			if (!ReferenceEquals(manager.DebugOnlyGetState(), state) || state.CurrentRoom?.IsVictoryRoom != true || manager.HasRunEnded)
			{
				Log.Warn($"[{ModInfo.Id}] Endless transition cancelled: the run is no longer at the Architect.");
				return;
			}

			EndlessRunModifier modifier = EnsureModifier(state);
			int loop = modifier.Loop + 1;
			Log.Info($"[{ModInfo.Id}] Starting endless loop {loop} ({settings}, players={state.Players.Count}).");

			modifier.Loop = loop;
			modifier.SpearPercent = settings.SpearPercent;
			modifier.ShieldPercent = settings.ShieldPercent;
			modifier.RewardFlags = settings.RewardFlags;
			modifier.FloorsBeforeLoop += Math.Max(0, state.TotalFloor);
			if (string.IsNullOrEmpty(modifier.OriginalSeed))
			{
				modifier.OriginalSeed = state.Rng.StringSeed ?? string.Empty;
			}

			// 1. Loop relics, while the Architect room (and its history entry) is still current.
			foreach (Player player in state.Players)
			{
				await LoopRewards.GrantAsync(player, loop, settings);
			}

			// 2. Forget per-loop progress. Map point history is indexed by act index, so it must restart with
			//    the act index; the floors are kept in the modifier.
			if (MapPointHistoryField!.GetValue(state) is List<List<MapPointHistoryEntry>> history)
			{
				history.Clear();
			}

			if (VisitedEventIdsField!.GetValue(state) is HashSet<ModelId> visited)
			{
				visited.Clear();
			}

			// 3. A new seed for the loop, applied in place so every object holding the run's RNGs stays valid.
			string loopSeed = DeriveLoopSeed(modifier.OriginalSeed, loop);
			ReseedInPlace(state.Rng, loopSeed);

			// 4. New acts, rooms, encounters and ancients.
			RebuildActs(state);
			manager.GenerateRooms();
			ChooseFirstActAncient(state);

			// 5. Relic pools would otherwise run dry over many loops and every reward would become a Circlet.
			RelicBags.Refill(state);

			// 6. The run timer stopped when the Act 3 boss died; let it run again.
			manager.WinTime = 0;
			ResetActChangeGuard(manager);
			NotifyHextech(state, loop);

			// 7. The official act entry: clears screens, exits the Architect room, generates the map, fires
			//    BeforeActEntered/AfterActEntered (Dread dominions, Cursed Run, ...), and enters the first room.
			await manager.EnterAct(0);
			ResetActChangeGuard(manager);

			if (manager.ShouldSave && !manager.HasRunEnded)
			{
				await SaveManager.Instance.SaveRun(null);
			}

			Log.Info($"[{ModInfo.Id}] Endless loop {loop} started: seed={loopSeed} acts=[{string.Join(", ", state.Acts.Select(a => a.Id.Entry))}].");
		}
		catch (Exception ex)
		{
			Log.Error($"[{ModInfo.Id}] Endless transition failed: {ex}");
			throw;
		}
		finally
		{
			_runningFor = null;
		}
	}

	private static EndlessRunModifier EnsureModifier(RunState state)
	{
		if (GetModifier(state) is { } existing)
		{
			return existing;
		}

		EndlessRunModifier modifier = (EndlessRunModifier)ModelDb.Modifier<EndlessRunModifier>().ToMutable();
		state.AddModifierDebug(modifier);
		modifier.OnRunCreated(state);
		return modifier;
	}

	internal static string DeriveLoopSeed(string originalSeed, int loop)
	{
		ulong value = StringHelper.GetDeterministicHashCode($"{originalSeed}|EndlessMode|{loop.ToString(CultureInfo.InvariantCulture)}");
		char[] seed = new char[10];
		for (int i = 0; i < seed.Length; i++)
		{
			seed[i] = SeedAlphabet[(int)(value % (ulong)SeedAlphabet.Length)];
			value /= (ulong)SeedAlphabet.Length;
		}

		return new string(seed);
	}

	/// <summary>
	/// Re-seeds the run's existing <see cref="RunRngSet"/> and every <see cref="Rng"/> in it. Replacing the set (as the
	/// original mod did) left the treasure-room synchronizer on the old RNG until the next reload, so treasure relics
	/// differed between a live session and a reloaded or rejoined one.
	/// </summary>
	private static void ReseedInPlace(RunRngSet set, string seed)
	{
		RunRngSet fresh = new(seed);
		RngStringSeedField!.SetValue(set, fresh.StringSeed);
		RngSeedField!.SetValue(set, fresh.Seed);
		set.LoadFromSerializable(fresh.ToSerializable());
	}

	/// <summary>
	/// Re-rolls every act that has a vanilla act slot and keeps (fresh copies of) acts added by other mods, so a
	/// 4-act run stays a 4-act run.
	/// </summary>
	private static void RebuildActs(RunState state)
	{
		List<ActModel> rolled = ActModel.GetRandomList(state.Rng.UpFront, state.UnlockState, state.Players.Count > 1).ToList();
		List<ActModel> acts = new(state.Acts.Count);
		for (int i = 0; i < state.Acts.Count; i++)
		{
			ActModel current = state.Acts[i];
			ActModel? replacement = rolled.FirstOrDefault(a => a.Index == current.Index && !acts.Any(used => used.Index == a.Index));
			ActModel canonical = replacement ?? ModelDb.GetById<ActModel>(current.Id);
			acts.Add(canonical.ToMutable());
		}

		ActsSetter!.Invoke(state, [acts]);
	}

	/// <summary>
	/// Act 1's own ancient is Neow, and a second Neow would reset HP and replay the run's start. Later loops open
	/// with Darv when the player has unlocked it, otherwise with a normal first floor.
	/// </summary>
	private static void ChooseFirstActAncient(RunState state)
	{
		AncientEventModel darv = ModelDb.AncientEvent<Darv>();
		bool hasDarv = state.UnlockState.SharedAncients.Any(a => a.Id == darv.Id);
		if (hasDarv && state.Acts.Count > 0)
		{
			state.Acts[0].GetRoomsDebug().Ancient = darv;
			state.ExtraFields.StartedWithNeow = true;
		}
		else
		{
			state.ExtraFields.StartedWithNeow = false;
		}
	}

	// The act-change synchronizer ignores votes for act indices it already left; a new loop starts at index 0 again.
	private static void ResetActChangeGuard(RunManager manager)
	{
		if (manager.ActChangeSynchronizer is not { } sync)
		{
			return;
		}

		ActChangeGuardField!.SetValue(sync, -1);
		if (ActChangeReadyField!.GetValue(sync) is List<bool> ready)
		{
			for (int i = 0; i < ready.Count; i++)
			{
				ready[i] = false;
			}
		}
	}

	// HextechRunes (same author as the original) resets its per-act rune state through this method.
	private static void NotifyHextech(RunState state, int loop)
	{
		foreach (ModifierModel modifier in state.Modifiers)
		{
			Type type = modifier.GetType();
			if (type.FullName != HextechModifierTypeName)
			{
				continue;
			}

			try
			{
				MethodInfo? reset = type.GetMethod("ResetForEndlessLoop", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [typeof(string)], null);
				reset?.Invoke(modifier, [$"EndlessMode loop {loop.ToString(CultureInfo.InvariantCulture)}"]);
			}
			catch (Exception ex)
			{
				Log.Warn($"[{ModInfo.Id}] HextechRunes loop reset failed: {ex.InnerException?.Message ?? ex.Message}");
			}
		}
	}
}
