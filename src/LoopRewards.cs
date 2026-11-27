using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Extensions;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace EndlessMode;

/// <summary>The relics every player receives when a loop starts.</summary>
internal static class LoopRewards
{
	public static EndlessOptionalReward TierFor(int loop) => loop switch
	{
		<= 1 => EndlessOptionalReward.MimicInfestation,
		2 => EndlessOptionalReward.TimeMaze,
		3 => EndlessOptionalReward.Muzzle,
		_ => EndlessOptionalReward.HorribleTrophy,
	};

	public static string OptionalRewardText(int loop, EndlessSettings settings)
	{
		EndlessOptionalReward tier = TierFor(loop);
		if (!settings.IsRewardEnabled(tier))
		{
			return string.Empty;
		}

		return tier switch
		{
			EndlessOptionalReward.MimicInfestation => EndlessConfigUi.Text("ENDLESS_MODE.enter.optional.mimic", ", and Mimic Infestation"),
			EndlessOptionalReward.TimeMaze => EndlessConfigUi.Text("ENDLESS_MODE.enter.optional.time_maze", ", and Time Maze"),
			EndlessOptionalReward.Muzzle => EndlessConfigUi.Text("ENDLESS_MODE.enter.optional.muzzle", ", and Muzzle"),
			_ => EndlessConfigUi.Text("ENDLESS_MODE.enter.optional.horrible_trophy", ", and Horrible Trophy"),
		};
	}

	public static async Task GrantAsync(Player player, int loop, EndlessSettings settings)
	{
		await GrantPlague<PlagueSpear>(player, loop, settings.SpearPercent);
		await GrantPlague<PlagueShield>(player, loop, settings.ShieldPercent);

		EndlessOptionalReward tier = TierFor(loop);
		if (!settings.IsRewardEnabled(tier))
		{
			return;
		}

		switch (tier)
		{
			case EndlessOptionalReward.MimicInfestation:
				await ObtainOnce<MimicInfestation>(player);
				break;
			case EndlessOptionalReward.TimeMaze:
				await ObtainOnce<TimeMaze>(player);
				break;
			case EndlessOptionalReward.Muzzle:
				await ObtainOnce<Muzzle>(player);
				break;
			default:
				await GrantTrophy(player);
				break;
		}
	}

	private static async Task GrantPlague<T>(Player player, int loop, int percent) where T : EndlessPlagueRelicBase
	{
		T? relic = player.GetRelic<T>();
		if (relic == null)
		{
			relic = (T)ModelDb.Relic<T>().ToMutable();
			relic.SetEffectPercent(percent);
			relic = (T)await RelicCmd.Obtain(relic, player);
		}

		relic.SetEffectPercent(percent);
		relic.EnsureStackCount(loop);
		relic.RefreshVars();
	}

	private static async Task ObtainOnce<T>(Player player) where T : RelicModel
	{
		if (player.GetRelic<T>() == null)
		{
			await RelicCmd.Obtain(ModelDb.Relic<T>().ToMutable(), player);
		}
	}

	private static async Task GrantTrophy(Player player)
	{
		HorribleTrophy? trophy = player.GetRelic<HorribleTrophy>();
		if (trophy == null)
		{
			// AfterObtained adds the first Enthralled.
			await RelicCmd.Obtain(ModelDb.Relic<HorribleTrophy>().ToMutable(), player);
			return;
		}

		trophy.EnsureStackCount(trophy.StackCount + 1);
		await CardPileCmd.AddCurseToDeck<Enthralled>(player);
	}
}

/// <summary>
/// Puts relics back into the relic pools at every loop. Vanilla pools are sized for one climb: without this, after a
/// few loops every relic reward becomes a Circlet and unbought shop relics are gone for good.
/// </summary>
internal static class RelicBags
{
	private static readonly RelicRarity[] Rarities = [RelicRarity.Common, RelicRarity.Uncommon, RelicRarity.Rare, RelicRarity.Shop];

	public static void Refill(RunState state)
	{
		Rng rng = state.Rng.UpFront;
		HashSet<ModelId> ownedByAnyone = new();
		foreach (Player player in state.Players)
		{
			HashSet<ModelId> owned = player.Relics.Select(r => r.Id).ToHashSet();
			ownedByAnyone.UnionWith(owned);
			IEnumerable<RelicModel> pool = ModelDb.RelicPool<SharedRelicPool>().GetUnlockedRelics(player.UnlockState)
				.Concat(player.Character.RelicPool.GetUnlockedRelics(player.UnlockState));
			int added = Refill(player.RelicGrabBag, pool, owned, rng);
			Log.Info($"[{ModInfo.Id}] Refilled {added} relics into player {player.NetId}'s pool.");
		}

		if (state.SharedRelicGrabBag.IsPopulated)
		{
			int added = Refill(state.SharedRelicGrabBag, ModelDb.RelicPool<SharedRelicPool>().GetUnlockedRelics(state.UnlockState), ownedByAnyone, rng);
			Log.Info($"[{ModInfo.Id}] Refilled {added} relics into the shared pool.");
		}
	}

	private static int Refill(RelicGrabBag bag, IEnumerable<RelicModel> pool, HashSet<ModelId> owned, Rng rng)
	{
		SerializableRelicGrabBag save = bag.ToSerializable();
		int added = 0;
		foreach (RelicRarity rarity in Rarities)
		{
			if (!save.RelicIdLists.TryGetValue(rarity, out List<ModelId>? ids))
			{
				ids = new List<ModelId>();
			}

			HashSet<ModelId> present = ids.ToHashSet();
			List<ModelId> missing = pool
				.Where(r => r.Rarity == rarity && !present.Contains(r.Id) && (r.IsStackable || !owned.Contains(r.Id)))
				.Select(r => r.Id)
				.Distinct()
				.ToList();
			if (missing.Count == 0)
			{
				continue;
			}

			missing.UnstableShuffle(rng);
			ids.AddRange(missing);
			save.RelicIdLists[rarity] = ids;
			added += missing.Count;
		}

		if (added > 0)
		{
			bag.LoadFromSerializable(save);
		}

		return added;
	}
}
