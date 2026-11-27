using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace EndlessMode;

/// <summary>
/// Runs saved by the original Endless Mode kept the loop state in the Plague relics. Rebuild the run modifier from
/// them when such a save is loaded. Peers load the same save, so every peer migrates identically.
/// </summary>
internal static class SaveMigration
{
	public static void AfterRunLoaded(RunState __result)
	{
		try
		{
			RunState state = __result;
			if (EndlessLoop.GetModifier(state) != null)
			{
				return;
			}

			int loop = 0;
			int spear = -1;
			int shield = -1;
			int floors = 0;
			foreach (Player player in state.Players)
			{
				if (player.GetRelic<PlagueSpear>() is { } s)
				{
					loop = Math.Max(loop, s.StackCount);
					spear = spear < 0 ? s.EffectPercent : spear;
					floors = Math.Max(floors, s.SavedFloorsBeforeLoop);
				}

				if (player.GetRelic<PlagueShield>() is { } h)
				{
					loop = Math.Max(loop, h.StackCount);
					shield = shield < 0 ? h.EffectPercent : shield;
					floors = Math.Max(floors, h.SavedFloorsBeforeLoop);
				}
			}

			if (loop <= 0)
			{
				return;
			}

			EndlessRunModifier modifier = (EndlessRunModifier)ModelDb.Modifier<EndlessRunModifier>().ToMutable();
			modifier.Loop = loop;
			modifier.SpearPercent = spear >= 0 ? spear : EndlessSettings.DefaultSpearPercent;
			modifier.ShieldPercent = shield >= 0 ? shield : EndlessSettings.DefaultShieldPercent;
			modifier.RewardFlags = EndlessSettings.AllRewardFlags;
			modifier.FloorsBeforeLoop = floors;
			modifier.OriginalSeed = state.Rng.StringSeed ?? string.Empty;
			state.AddModifierDebug(modifier);
			Log.Info($"[{ModInfo.Id}] Migrated an Endless Mode save from the original mod: loop {loop}, +{modifier.SpearPercent}%/+{modifier.ShieldPercent}% per loop.");
		}
		catch (Exception ex)
		{
			Log.Error($"[{ModInfo.Id}] Save migration failed: {ex}");
		}
	}
}
