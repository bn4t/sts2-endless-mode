using System.Runtime.CompilerServices;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace EndlessMode;

/// <summary>
/// The single source of truth for an endless run. It is added to <see cref="RunState.Modifiers"/> when the first
/// loop starts, so it is saved with the run, sent to rejoining players, and receives hooks no matter which
/// players are alive. It replaces the original mod's "primary player's relic" logic, which stopped scaling
/// enemies when the host died.
/// </summary>
public sealed class EndlessRunModifier : ModifierModel
{
	private int _loop;
	private int _spearPercent = EndlessSettings.DefaultSpearPercent;
	private int _shieldPercent = EndlessSettings.DefaultShieldPercent;
	private int _rewardFlags = EndlessSettings.AllRewardFlags;
	private int _floorsBeforeLoop;
	private string _originalSeed = string.Empty;

	/// <summary>Completed Architect visits, i.e. the number of the loop currently being played (0 before the first loop).</summary>
	[SavedProperty]
	public int Loop
	{
		get => _loop;
		set { AssertMutable(); _loop = Math.Max(0, value); }
	}

	[SavedProperty]
	public int SpearPercent
	{
		get => _spearPercent;
		set { AssertMutable(); _spearPercent = EndlessSettings.ClampPercent(value); }
	}

	[SavedProperty]
	public int ShieldPercent
	{
		get => _shieldPercent;
		set { AssertMutable(); _shieldPercent = EndlessSettings.ClampPercent(value); }
	}

	[SavedProperty]
	public int RewardFlags
	{
		get => _rewardFlags;
		set { AssertMutable(); _rewardFlags = value & EndlessSettings.AllRewardFlags; }
	}

	/// <summary>Floors climbed in previous loops (map point history is reset every loop).</summary>
	[SavedProperty]
	public int FloorsBeforeLoop
	{
		get => _floorsBeforeLoop;
		set { AssertMutable(); _floorsBeforeLoop = Math.Max(0, value); }
	}

	/// <summary>The run's seed before the first loop re-seeded it, for display and loop seed derivation.</summary>
	[SavedProperty]
	public string OriginalSeed
	{
		get => _originalSeed;
		set { AssertMutable(); _originalSeed = value ?? string.Empty; }
	}

	public EndlessSettings Settings => new(SpearPercent, ShieldPercent, RewardFlags);

	public decimal DamageMultiplier => Multiplier(SpearPercent);

	public decimal ToughnessMultiplier => Multiplier(ShieldPercent);

	private decimal Multiplier(int percent) => 1m + percent / 100m * Loop;

	public override LocString Description
	{
		get
		{
			LocString text = new("modifiers", Id.Entry + ".description");
			text.Add("Loop", Loop);
			text.Add("Spear", SpearPercent * Loop);
			text.Add("Shield", ShieldPercent * Loop);
			return text;
		}
	}

	// The game shows modifiers' Neow options when a run has modifiers. This one has none.
	public override Func<Task>? GenerateNeowOption(EventModel eventModel) => null;

	public override decimal ModifyDamageMultiplicative(Creature? target, decimal amount, ValueProp props, Creature? dealer, CardModel? cardSource, CardPlay? cardPlay)
	{
		if (Loop <= 0 || dealer is not { Side: CombatSide.Enemy } || amount <= 0m || !props.HasFlag(ValueProp.Move) || props.HasFlag(ValueProp.Unpowered))
		{
			return 1m;
		}

		return DamageMultiplier;
	}

	public override decimal ModifyBlockMultiplicative(Creature target, decimal block, ValueProp props, CardModel? cardSource, CardPlay? cardPlay)
	{
		if (Loop <= 0 || target is not { Side: CombatSide.Enemy } || block <= 0m)
		{
			return 1m;
		}

		return ToughnessMultiplier;
	}

	// ---- Enemy HP -------------------------------------------------------------------------------------------------
	// Initial enemies are scaled at combat start (after monsters' own AfterAddedToRoom HP rolls), spawned enemies when
	// they join, and monsters that set a new absolute max HP mid-fight (Test Subject revives, Tough Egg hatching,
	// Decimillipede segments) through the patches in Patches.ScaleAbsoluteEnemyHp. Each creature is scaled once;
	// the table is weak, so finished combats don't keep creatures alive.

	internal const decimal HpCap = 999_999_999m;

	private static readonly ConditionalWeakTable<Creature, object> ScaledCreatures = new();

	internal static bool IsScalableEnemy(Creature creature)
	{
		return creature.Side == CombatSide.Enemy
			&& creature.HpDisplay == HpDisplay.Normal
			&& creature.MaxHp > 0
			&& creature.MaxHp < HpCap;
	}

	internal static void MarkScaled(Creature creature) => ScaledCreatures.AddOrUpdate(creature, ScaledCreatures);

	internal static decimal ScaleHp(decimal amount, decimal multiplier) => Math.Min(HpCap, Math.Ceiling(amount * multiplier));

	public override async Task BeforeCombatStart()
	{
		if (Loop <= 0 || CombatManager.Instance.DebugOnlyGetState() is not { } combat)
		{
			return;
		}

		foreach (Creature enemy in combat.Enemies.ToList())
		{
			await ScaleNewEnemy(enemy);
		}
	}

	public override Task AfterCreatureAddedToCombat(Creature creature)
	{
		return Loop <= 0 ? Task.CompletedTask : ScaleNewEnemy(creature);
	}

	private async Task ScaleNewEnemy(Creature creature)
	{
		if (!IsScalableEnemy(creature) || ScaledCreatures.TryGetValue(creature, out _))
		{
			return;
		}

		MarkScaled(creature);
		decimal multiplier = ToughnessMultiplier;
		if (multiplier == 1m)
		{
			return;
		}

		bool wasFull = creature.CurrentHp >= creature.MaxHp;
		await CreatureCmd.SetMaxHp(creature, ScaleHp(creature.MaxHp, multiplier));
		// Something already lowered this enemy's HP on purpose (Fur Coat sets it to 1): keep that.
		if (wasFull)
		{
			await CreatureCmd.SetCurrentHp(creature, creature.MaxHp);
		}
	}

	// ---- Enemy powers measured in HP -------------------------------------------------------------------------------
	// Plow and Shriek trigger below an HP threshold, and Hard to Kill / Hardened Shell cap the HP lost per hit or turn;
	// all four scale with the HP (as in the original mod, and as HextechRunes normalizes them). Nothing else needs it:
	// block from powers already passes through ModifyBlockMultiplicative and heals from Regen/Reattach through the
	// heal patch, so scaling those amounts would count the multiplier twice.

	public override bool TryModifyPowerAmountReceived(PowerModel canonicalPower, Creature target, decimal amount, Creature? applier, out decimal modifiedAmount)
	{
		modifiedAmount = amount;
		if (Loop <= 0 || amount <= 0m || target.Side != CombatSide.Enemy || canonicalPower is not (PlowPower or ShriekPower or HardToKillPower or HardenedShellPower))
		{
			return false;
		}

		modifiedAmount = ScaleHp(amount, ToughnessMultiplier);
		return modifiedAmount != amount;
	}
}
