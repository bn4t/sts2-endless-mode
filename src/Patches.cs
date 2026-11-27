using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace EndlessMode;

/// <summary>
/// All Harmony patches. Each is installed on its own, so a game update that removes one target disables only that
/// fix (and logs it) instead of the whole mod. Patches marked "core" are required for endless mode to be offered.
/// </summary>
internal static class Patches
{
	private static Harmony? _harmony;
	private static int _failures;

	public static bool InstallAll()
	{
		_harmony = new Harmony(ModInfo.HarmonyId);
		bool core = true;

		// Core: the Architect option and vote, and multiplayer message routing across loops.
		core &= Prefix(typeof(EventModel), "SetEventState", [typeof(MegaCrit.Sts2.Core.Localization.LocString), typeof(IEnumerable<EventOption>)], typeof(ArchitectFlow), nameof(ArchitectFlow.SetEventStatePrefix));
		core &= Prefix(typeof(TheArchitect), "WinRun", Type.EmptyTypes, typeof(ArchitectFlow), nameof(ArchitectFlow.WinRunPrefix));
		core &= Prefix(typeof(RunLocationTargetedMessageBuffer), nameof(RunLocationTargetedMessageBuffer.OnLocationChanged), [typeof(RunLocation)], typeof(Patches), nameof(PruneVisitedLocations));
		core &= Prefix(typeof(ActChangeSynchronizer), nameof(ActChangeSynchronizer.OnPlayerReady), [typeof(Player), typeof(int)], typeof(Patches), nameof(DropStaleActVotes));

		// Enemy scaling for monsters that set their own max HP mid-combat.
		Prefix(typeof(CreatureCmd), nameof(CreatureCmd.SetMaxAndCurrentHp), [typeof(Creature), typeof(decimal)], typeof(Patches), nameof(ScaleAbsoluteEnemyHp));
		Prefix(typeof(TestSubject), "Revive", [typeof(int)], typeof(Patches), nameof(ScaleTestSubjectRevive));
		Prefix(typeof(CreatureCmd), nameof(CreatureCmd.Heal), [typeof(Creature), typeof(decimal), typeof(bool)], typeof(Patches), nameof(ModifyHeal));
		Prefix(typeof(CreatureCmd), nameof(CreatureCmd.GainMaxHp), [typeof(Creature), typeof(decimal)], typeof(Patches), nameof(MuzzleBlocksMaxHpGain));

		// Soft-lock and duplicate fixes that only matter after looping.
		Postfix(typeof(AncientEventModel), "AllowedOptions", [typeof(IEnumerable<EventOption>)], typeof(Patches), nameof(FilterOwnedAncientRelics));
		Prefix(typeof(PaelsWing), nameof(PaelsWing.TryModifyCardRewardAlternatives), [typeof(Player), typeof(CardReward), typeof(List<CardRewardAlternative>)], typeof(Patches), nameof(LimitCardRewardAlternatives));

		// Relic art, config UI, lifecycle and old-save migration.
		PrefixGetter(typeof(RelicModel), nameof(RelicModel.Icon), nameof(RelicIcon));
		PrefixGetter(typeof(RelicModel), nameof(RelicModel.IconOutline), nameof(RelicIconOutline));
		PrefixGetter(typeof(RelicModel), nameof(RelicModel.BigIcon), nameof(RelicIcon));
		PrefixGetter(typeof(ModifierModel), nameof(ModifierModel.Icon), nameof(ModifierIcon));
		Postfix(typeof(NCharacterSelectScreen), nameof(NCharacterSelectScreen._Ready), Type.EmptyTypes, typeof(EndlessConfigUi), nameof(EndlessConfigUi.CharacterSelectReadyPostfix));
		Postfix(typeof(RunManager), nameof(RunManager.Launch), Type.EmptyTypes, typeof(Patches), nameof(OnRunLifecycle));
		Postfix(typeof(RunManager), nameof(RunManager.CleanUp), [typeof(bool)], typeof(Patches), nameof(OnRunLifecycle));
		Postfix(typeof(RunState), nameof(RunState.FromSerializable), [typeof(SerializableRun)], typeof(SaveMigration), nameof(SaveMigration.AfterRunLoaded));

		Log.Info($"[{ModInfo.Id}] Harmony patches installed ({_failures} failed, core {(core ? "ok" : "MISSING")}).");
		return core;
	}

	// ---- Installation helpers --------------------------------------------------------------------------------------

	private static bool Prefix(Type target, string method, Type[] args, Type patchType, string patchMethod) => Patch(target, method, args, patchType, patchMethod, prefix: true);

	private static bool Postfix(Type target, string method, Type[] args, Type patchType, string patchMethod) => Patch(target, method, args, patchType, patchMethod, prefix: false);

	private static bool Patch(Type target, string method, Type[] args, Type patchType, string patchMethod, bool prefix)
	{
		try
		{
			MethodBase? original = AccessTools.Method(target, method, args);
			MethodInfo? patch = AccessTools.Method(patchType, patchMethod);
			if (original == null || patch == null)
			{
				throw new MissingMethodException($"{target.FullName}.{method}");
			}

			HarmonyMethod harmonyMethod = new(patch);
			_harmony!.Patch(original, prefix: prefix ? harmonyMethod : null, postfix: prefix ? null : harmonyMethod);
			return true;
		}
		catch (Exception ex)
		{
			_failures++;
			Log.Error($"[{ModInfo.Id}] Could not patch {target.Name}.{method}: {ex.Message}");
			return false;
		}
	}

	private static void PrefixGetter(Type target, string property, string patchMethod)
	{
		try
		{
			MethodInfo? getter = AccessTools.PropertyGetter(target, property) ?? throw new MissingMethodException($"{target.FullName}.{property}");
			_harmony!.Patch(getter, prefix: new HarmonyMethod(AccessTools.Method(typeof(Patches), patchMethod)));
		}
		catch (Exception ex)
		{
			_failures++;
			Log.Error($"[{ModInfo.Id}] Could not patch {target.Name}.{property}: {ex.Message}");
		}
	}

	private static EndlessRunModifier? CurrentModifier() => EndlessLoop.GetModifier(RunManager.Instance?.DebugOnlyGetState());

	// ---- Multiplayer routing -----------------------------------------------------------------------------------------

	private static readonly FieldInfo? VisitedLocationsField = Reflect.Field(typeof(RunLocationTargetedMessageBuffer), "_visitedLocations");

	/// <summary>
	/// The buffer delivers a peer's message immediately when its location was "already visited", and it never forgets a
	/// location. After a loop, every act-1 location looks visited, so a faster teammate's shop purchases, rest choices
	/// or Neow picks were applied before the slower peer even entered the room (lost purchases, desyncs). Whenever the
	/// act changes, forget the act after it: no peer can be more than one act ahead, so those entries can only be
	/// leftovers from the previous loop. Vanilla's single climb never revisits an act, so it is unaffected.
	/// </summary>
	private static void PruneVisitedLocations(RunLocationTargetedMessageBuffer __instance, RunLocation location)
	{
		try
		{
			int previousAct = __instance.CurrentLocation.mapLocation.actIndex;
			int nextAct = location.mapLocation.actIndex;
			int actCount = RunManager.Instance?.DebugOnlyGetState()?.Acts.Count ?? 0;
			if (previousAct == nextAct || actCount < 2 || VisitedLocationsField?.GetValue(__instance) is not HashSet<RunLocation> visited)
			{
				return;
			}

			// Never forget the act being left: a jump that skips an act (the dev console's "act" command) would
			// otherwise drop a slower peer's last messages for it.
			int staleAct = (nextAct + 1) % actCount;
			if (staleAct != previousAct)
			{
				visited.RemoveWhere(l => l.mapLocation.actIndex == staleAct);
			}
		}
		catch (Exception ex)
		{
			Log.Error($"[{ModInfo.Id}] Location pruning failed: {ex.Message}");
		}
	}

	/// <summary>Vanilla ignores act votes from earlier acts; after a loop, also ignore leftovers from later ones.</summary>
	private static bool DropStaleActVotes(Player player, int actIndex)
	{
		RunState? state = RunManager.Instance?.DebugOnlyGetState();
		if (state == null || state.CurrentRoom?.IsVictoryRoom == true || actIndex <= state.CurrentActIndex)
		{
			return true;
		}

		Log.Warn($"[{ModInfo.Id}] Ignored a stale act vote from {player.NetId} for act {actIndex} (current {state.CurrentActIndex}).");
		return false;
	}

	// ---- HP --------------------------------------------------------------------------------------------------------

	private static void ScaleAbsoluteEnemyHp(Creature creature, ref decimal amount)
	{
		if (amount <= 0m || amount >= EndlessRunModifier.HpCap || creature.Side != CombatSide.Enemy || CurrentModifier() is not { Loop: > 0 } modifier)
		{
			return;
		}

		if (creature.HpDisplay == HpDisplay.Normal)
		{
			amount = EndlessRunModifier.ScaleHp(amount, modifier.ToughnessMultiplier);
			EndlessRunModifier.MarkScaled(creature);
		}
	}

	private static void ScaleTestSubjectRevive(ref int baseRespawnHp)
	{
		if (baseRespawnHp > 0 && CurrentModifier() is { Loop: > 0 } modifier)
		{
			baseRespawnHp = (int)Math.Min(int.MaxValue / 4, EndlessRunModifier.ScaleHp(baseRespawnHp, modifier.ToughnessMultiplier));
		}
	}

	private static void ModifyHeal(Creature creature, ref decimal amount)
	{
		if (amount <= 0m || creature == null)
		{
			return;
		}

		if (creature.Side == CombatSide.Enemy)
		{
			if (CurrentModifier() is { Loop: > 0 } modifier)
			{
				amount = EndlessRunModifier.ScaleHp(amount, modifier.ToughnessMultiplier);
			}

			return;
		}

		// Muzzle halves the owner's healing. Rest-site heals are already halved by Muzzle.ModifyRestSiteHealAmount
		// (so the rest site shows the right number).
		Player? player = creature.Player;
		if (player?.GetRelic<Muzzle>() != null && player.RunState.CurrentRoom is not RestSiteRoom)
		{
			amount = Math.Floor(amount * 0.5m);
		}
	}

	private static bool MuzzleBlocksMaxHpGain(Creature creature, decimal amount, ref Task __result)
	{
		if (amount > 0m && creature.Player?.GetRelic<Muzzle>() is { } muzzle)
		{
			muzzle.Flash();
			__result = Task.CompletedTask;
			return false;
		}

		return true;
	}

	// ---- Duplicate relics from repeated ancients -------------------------------------------------------------------

	/// <summary>
	/// Ancients never check what you already own, because a single climb meets each one once. In later loops they
	/// offered relics you had, and a second Pael's Wing (or Touch of Orobas) broke card rewards / starter relics.
	/// </summary>
	private static void FilterOwnedAncientRelics(AncientEventModel __instance, List<EventOption> __result)
	{
		if (__instance.Owner is not { } owner || EndlessLoop.CompletedLoops(owner.RunState) <= 0)
		{
			return;
		}

		__result.RemoveAll(o => o.Relic is { IsStackable: false } relic && owner.Relics.Any(r => r.Id == relic.Id));
	}

	/// <summary>The card reward screen supports at most two alternatives and throws past that (soft-lock).</summary>
	private static bool LimitCardRewardAlternatives(List<CardRewardAlternative> alternatives, ref bool __result)
	{
		if (alternatives.Count >= 2)
		{
			__result = false;
			return false;
		}

		return true;
	}

	// ---- Relic art --------------------------------------------------------------------------------------------------

	private static bool RelicIcon(RelicModel __instance, ref Texture2D __result)
	{
		if (__instance is EndlessRelicBase relic && RelicTextures.GetIcon(relic) is { } texture)
		{
			__result = texture;
			return false;
		}

		return true;
	}

	private static bool RelicIconOutline(RelicModel __instance, ref Texture2D __result)
	{
		if (__instance is EndlessRelicBase relic && RelicTextures.GetOutline(relic) is { } texture)
		{
			__result = texture;
			return false;
		}

		return true;
	}

	private static bool ModifierIcon(ModifierModel __instance, ref Texture2D __result)
	{
		if (__instance is EndlessRunModifier && RelicTextures.GetModifierIcon() is { } texture)
		{
			__result = texture;
			return false;
		}

		return true;
	}

	// ---- Lifecycle ----------------------------------------------------------------------------------------------------

	private static void OnRunLifecycle() => EndlessLoop.ResetForNewRun();
}
