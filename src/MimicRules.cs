using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Runs;

namespace EndlessMode;

internal static class MimicRules
{
	/// <summary>Only the first player holding Mimic Infestation converts the shared map, so it is converted once.</summary>
	public static bool ShouldConvertMap(MimicInfestation relic, IRunState runState)
	{
		foreach (Player player in runState.Players)
		{
			MimicInfestation? first = player.GetRelic<MimicInfestation>();
			if (first != null)
			{
				return ReferenceEquals(first, relic);
			}
		}

		return false;
	}

	/// <summary>
	/// The Treasure Map card (Spoils Map) marks a treasure site worth 600 gold. Converting that site to an elite
	/// lost the gold and forced every path through a scaled elite, so it is left alone.
	/// </summary>
	public static bool CanConvert(IRunState runState, ActMap map, MapPoint point, int actIndex)
	{
		if (map is SpoilsActMap)
		{
			return false;
		}

		foreach (Player player in runState.Players)
		{
			foreach (var card in player.Deck.Cards)
			{
				if (card is SpoilsMap spoils && spoils.SpoilsActIndex == actIndex && spoils.SpoilsCoord is { } coord && coord.Equals(point.coord))
				{
					return false;
				}
			}
		}

		return true;
	}

	public static bool IsSpoilsSite(Player player)
	{
		MapPoint? point = player.RunState.CurrentMapPoint;
		return point != null && point.Quests.Any(q => q is SpoilsMap);
	}
}
