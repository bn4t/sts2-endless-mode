using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Runs;

namespace EndlessMode;

[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
	/// <summary>False when a game update broke something endless mode can't work without; the option is then hidden.</summary>
	internal static bool CoreReady { get; private set; }

	public static void Initialize()
	{
		try
		{
			// Relics outside every pool crash the compendium and inspect screens (RelicModel.Pool).
			ModHelper.AddModelToPool<EventRelicPool, PlagueSpear>();
			ModHelper.AddModelToPool<EventRelicPool, PlagueShield>();
			ModHelper.AddModelToPool<EventRelicPool, MimicInfestation>();
			ModHelper.AddModelToPool<EventRelicPool, TimeMaze>();
			ModHelper.AddModelToPool<EventRelicPool, Muzzle>();
			ModHelper.AddModelToPool<EventRelicPool, HorribleTrophy>();
		}
		catch (Exception ex)
		{
			Log.Error($"[{ModInfo.Id}] Could not register relics: {ex}");
		}

		bool patched;
		try
		{
			patched = Patches.InstallAll();
		}
		catch (Exception ex)
		{
			Log.Error($"[{ModInfo.Id}] Harmony setup failed: {ex}");
			patched = false;
		}

		string? missing = EndlessLoop.MissingMembers() ?? ArchitectFlow.MissingMembers();
		if (missing != null)
		{
			Log.Error($"[{ModInfo.Id}] This game version changed members endless mode needs ({missing}). Endless mode is disabled.");
		}

		CoreReady = patched && missing == null;
		Log.Info($"[{ModInfo.Id}] Endless Mode {typeof(ModEntry).Assembly.GetName().Version} loaded (ready={CoreReady}).");
	}

	/// <summary>
	/// Enemy toughness multiplier for the current loop (1 outside endless). Used by HextechRunes through reflection:
	/// keep the name, the static signature and the decimal return type.
	/// </summary>
	public static decimal GetEnemyEndlessScalingMultiplier(IRunState? runState)
	{
		EndlessRunModifier? modifier = EndlessLoop.GetModifier(runState);
		return modifier is { Loop: > 0 } ? modifier.ToughnessMultiplier : 1m;
	}
}

/// <summary>
/// Read-only API for other mods (CustomDifficulty reflects on it by name). Signatures match the original Endless Mode:
/// parameterless, about the current run, never throwing, 0 outside endless mode.
/// </summary>
public static class EndlessModeInterop
{
	/// <summary>Completed Architect visits: 0 before endless, 1 during the first loop, and so on.</summary>
	public static int GetCompletedLoopCount() => Safe(state => EndlessLoop.CompletedLoops(state));

	/// <summary>Floors climbed before the current loop started.</summary>
	public static int GetTotalFloorsBeforeCurrentLoop() => Safe(state => EndlessLoop.GetModifier(state)?.FloorsBeforeLoop ?? 0);

	/// <summary>Floors climbed in the whole run, across loops.</summary>
	public static int GetCumulativeTotalFloor() => Safe(state => (EndlessLoop.GetModifier(state)?.FloorsBeforeLoop ?? 0) + state.TotalFloor);

	private static int Safe(Func<RunState, int> read)
	{
		try
		{
			return RunManager.Instance?.DebugOnlyGetState() is RunState state ? read(state) : 0;
		}
		catch (Exception ex)
		{
			Log.Warn($"[{ModInfo.Id}] Interop call failed: {ex.Message}");
			return 0;
		}
	}
}
