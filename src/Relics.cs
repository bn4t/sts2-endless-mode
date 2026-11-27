using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Entities.Rewards;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace EndlessMode;

// Class names and [SavedProperty] names are part of the save format (model IDs are derived from the class
// name). They match the original Endless Mode so existing endless saves keep loading. Do not rename them.

public abstract class EndlessRelicBase : RelicModel
{
	private readonly string _iconFileName;

	protected EndlessRelicBase(string iconFileName)
	{
		_iconFileName = iconFileName;
	}

	public override RelicRarity Rarity => RelicRarity.Event;

	public override string PackedIconPath => $"res://{ModInfo.Id}/images/relics/{_iconFileName}";

	protected override string PackedIconOutlinePath => PackedIconPath;

	protected override string BigIconPath => PackedIconPath;

	internal string EmbeddedIconResourceName => $"{ModInfo.Id}.images.relics.{_iconFileName}";
}

public abstract class EndlessStackingRelicBase : EndlessRelicBase
{
	protected EndlessStackingRelicBase(string iconFileName)
		: base(iconFileName)
	{
	}

	[SavedProperty(SerializationCondition.SaveIfNotTypeDefault)]
	public int SavedStackCount
	{
		get => StackCount;
		set => EnsureStackCount(value, flash: false);
	}

	public override bool IsStackable => true;

	public override bool ShowCounter => true;

	public override int DisplayAmount => IsCanonical ? 0 : StackCount;

	/// <summary>Raises the stack count to at least <paramref name="target"/> (never lowers it). Returns the number of stacks added.</summary>
	public int EnsureStackCount(int target, bool flash = true)
	{
		int goal = Math.Max(1, target);
		int before = StackCount;
		while (StackCount < goal)
		{
			IncrementStackCount();
		}

		if (StackCount != before)
		{
			InvokeDisplayAmountChanged();
			if (flash)
			{
				Flash();
			}
		}

		return StackCount - before;
	}
}

/// <summary>
/// Plague Spear and Plague Shield show each player how strong the enemies have become. They hold no gameplay
/// logic: the scaling itself lives in <see cref="EndlessRunModifier"/>, so it keeps working when the relic's
/// owner is dead, and it can't be lost by trading the relic away.
/// </summary>
public abstract class EndlessPlagueRelicBase : EndlessStackingRelicBase
{
	private int _effectPercent = -1;

	protected EndlessPlagueRelicBase(string iconFileName)
		: base(iconFileName)
	{
	}

	protected abstract int DefaultEffectPercent { get; }

	public int EffectPercent => _effectPercent >= 0 ? _effectPercent : DefaultEffectPercent;

	protected override IEnumerable<DynamicVar> CanonicalVars => [new IntVar("Percent", EffectPercent), new IntVar("Total", 0)];

	[SavedProperty]
	public int SavedEffectPercent
	{
		get => EffectPercent;
		set => SetEffectPercent(value);
	}

	/// <summary>Kept only so saves from the original Endless Mode load; migrated into the run modifier.</summary>
	[SavedProperty(SerializationCondition.SaveIfNotTypeDefault)]
	public int SavedFloorsBeforeLoop { get; set; }

	public void SetEffectPercent(int percent)
	{
		_effectPercent = EndlessSettings.ClampPercent(percent);
		RefreshVars();
	}

	public void RefreshVars()
	{
		if (IsCanonical)
		{
			return;
		}

		if (DynamicVars.TryGetValue("Percent", out DynamicVar? percentVar))
		{
			percentVar.BaseValue = EffectPercent;
		}

		if (DynamicVars.TryGetValue("Total", out DynamicVar? totalVar))
		{
			totalVar.BaseValue = EffectPercent * StackCount;
		}
	}
}

public sealed class PlagueSpear : EndlessPlagueRelicBase
{
	public PlagueSpear()
		: base("spear.png")
	{
	}

	protected override int DefaultEffectPercent => EndlessSettings.DefaultSpearPercent;
}

public sealed class PlagueShield : EndlessPlagueRelicBase
{
	public PlagueShield()
		: base("shield.png")
	{
	}

	protected override int DefaultEffectPercent => EndlessSettings.DefaultShieldPercent;
}

/// <summary>Loop 1 curse: treasure rooms become elites, and elites stop dropping relics.</summary>
public sealed class MimicInfestation : EndlessRelicBase
{
	public MimicInfestation()
		: base("mimic.png")
	{
	}

	public override ActMap ModifyGeneratedMapLate(IRunState runState, ActMap map, int actIndex)
	{
		// The map is shared by all players: only the first living owner converts it, so the result does not
		// depend on how many players hold this relic, and the conversion is identical on every peer.
		if (!MimicRules.ShouldConvertMap(this, runState))
		{
			return map;
		}

		foreach (MapPoint point in map.GetAllMapPoints())
		{
			if (point.PointType == MapPointType.Treasure && MimicRules.CanConvert(runState, map, point, actIndex))
			{
				point.PointType = MapPointType.Elite;
			}
		}

		return map;
	}

	public override bool ShouldGenerateTreasure(Player player)
	{
		// The Treasure Map's marked site still pays out (and still has its relic).
		return player != Owner || MimicRules.IsSpoilsSite(player);
	}

	public override bool TryModifyRewards(Player player, List<Reward> rewards, AbstractRoom? room)
	{
		if (player != Owner || room is not CombatRoom { RoomType: RoomType.Elite })
		{
			return false;
		}

		return rewards.RemoveAll(static reward => reward is RelicReward) > 0;
	}
}

/// <summary>Loop 2 curse: at most 15 cards per turn. Counts from combat history like Velvet Choker, so it survives reloads.</summary>
public sealed class TimeMaze : EndlessRelicBase
{
	public const int CardLimit = 15;

	public TimeMaze()
		: base("maze.png")
	{
	}

	public override bool ShowCounter => CombatManager.Instance.IsInProgress;

	public override int DisplayAmount => IsCanonical ? 0 : CardsPlayedThisTurn();

	protected override IEnumerable<DynamicVar> CanonicalVars => [new CardsVar(CardLimit)];

	private int CardsPlayedThisTurn()
	{
		if (!CombatManager.Instance.IsInProgress || Owner?.Creature?.CombatState is not { } combatState)
		{
			return 0;
		}

		return CombatManager.Instance.History.CardPlaysStarted.Count(e => e.HappenedThisTurn(combatState) && e.CardPlay.Player == Owner);
	}

	public override bool ShouldPlay(CardModel card, AutoPlayType autoPlayType)
	{
		return card.Owner != Owner || CardsPlayedThisTurn() < CardLimit;
	}

	public override Task AfterCardPlayed(PlayerChoiceContext choiceContext, CardPlay cardPlay)
	{
		InvokeDisplayAmountChanged();
		return Task.CompletedTask;
	}

	public override Task AfterRoomEntered(AbstractRoom room)
	{
		InvokeDisplayAmountChanged();
		return Task.CompletedTask;
	}

	public override Task AfterCombatEnd(CombatRoom room)
	{
		InvokeDisplayAmountChanged();
		return Task.CompletedTask;
	}

	public override Task BeforeSideTurnStart(PlayerChoiceContext choiceContext, CombatSide side, IReadOnlyList<Creature> participants, ICombatState combatState)
	{
		InvokeDisplayAmountChanged();
		return Task.CompletedTask;
	}
}

/// <summary>Loop 3 curse: max HP can no longer increase and healing is halved (rest sites included). See <see cref="Patches"/>.</summary>
public sealed class Muzzle : EndlessRelicBase
{
	public Muzzle()
		: base("muzzle.png")
	{
	}

	public override decimal ModifyRestSiteHealAmount(Creature creature, decimal amount)
	{
		return Owner != null && creature == Owner.Creature ? amount * 0.5m : amount;
	}
}

/// <summary>Loop 4+ curse: every stack adds one Enthralled to the deck.</summary>
public sealed class HorribleTrophy : EndlessStackingRelicBase
{
	public HorribleTrophy()
		: base("trophy.png")
	{
	}

	public override async Task AfterObtained()
	{
		if (Owner != null)
		{
			await CardPileCmd.AddCurseToDeck<Enthralled>(Owner);
		}
	}
}
