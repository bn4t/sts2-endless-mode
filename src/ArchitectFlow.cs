using System.Reflection;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;

namespace EndlessMode;

/// <summary>
/// Adds "Enter Endless Mode" to the Architect and runs the vote.
/// <list type="bullet">
/// <item>The option is a local "proceed" option, so the game never broadcasts it as an event choice. (Each peer builds
/// its own copy of every player's Architect dialogue from its own profile, so copies can differ in length; the
/// original mod broadcast the choice and desynced or crashed when they did.)</item>
/// <item>The vote itself is a <see cref="EndlessVoteAction"/> in the host-ordered action queue. When every player has
/// voted, the host sends <see cref="EndlessStartAction"/> with its settings, and every peer starts the same loop.</item>
/// <item>A player who picks the vanilla Proceed ends their run as usual and cancels the vote for everyone else.</item>
/// </list>
/// </summary>
internal static class ArchitectFlow
{
	private const string EnterKey = "ENDLESS_MODE.enter";
	private const string WaitingKey = "ENDLESS_MODE.waiting";
	private const string StartingKey = "ENDLESS_MODE.starting";
	private const string DeclinedKey = "ENDLESS_MODE.declined";

	private static readonly MethodInfo? SetEventStateMethod = Reflect.Method(typeof(EventModel), "SetEventState", typeof(LocString), typeof(IEnumerable<EventOption>));
	private static readonly MethodInfo? CreateProceedOptionMethod = Reflect.Method(typeof(TheArchitect), "CreateProceedOption");
	private static readonly MethodInfo? IsProceedSetter = Reflect.PropertySetter(typeof(EventOption), nameof(EventOption.IsProceed));

	private static readonly HashSet<ulong> Votes = new();
	private static RunState? _sessionState;
	private static int _sessionLoop = -1;
	private static bool _declined;
	private static bool _startRequested;
	private static bool _started;

	public static string? MissingMembers()
	{
		List<string> missing = new();
		if (SetEventStateMethod == null) missing.Add("EventModel.SetEventState");
		if (CreateProceedOptionMethod == null) missing.Add("TheArchitect.CreateProceedOption");
		if (IsProceedSetter == null) missing.Add("EventOption.IsProceed setter");
		return missing.Count == 0 ? null : string.Join(", ", missing);
	}

	public static void Reset()
	{
		Votes.Clear();
		_sessionState = null;
		_sessionLoop = -1;
		_declined = false;
		_startRequested = false;
		_started = false;
	}

	private static void EnsureSession(RunState state, int loop)
	{
		if (ReferenceEquals(_sessionState, state) && _sessionLoop == loop)
		{
			return;
		}

		Reset();
		_sessionState = state;
		_sessionLoop = loop;
	}

	private static bool IsAtArchitect(RunState? state)
	{
		return state != null
			&& ReferenceEquals(RunManager.Instance.DebugOnlyGetState(), state)
			&& !RunManager.Instance.HasRunEnded
			&& state.CurrentRoom?.IsVictoryRoom == true;
	}

	private static bool IsHostOrSolo => RunManager.Instance.NetService?.Type is NetGameType.Host or NetGameType.Singleplayer;

	// ---- Harmony: EventModel.SetEventState prefix ------------------------------------------------------------

	public static void SetEventStatePrefix(EventModel __instance, ref IEnumerable<EventOption> eventOptions)
	{
		try
		{
			if (__instance is not TheArchitect || __instance.Owner?.RunState is not RunState state || !EndlessLoop.IsAvailable(state))
			{
				return;
			}

			List<EventOption> options = new(eventOptions);
			if (options.Count == 0 || options.Any(IsOwnOption))
			{
				// Empty means "finished" and must stay empty; our own pages already contain what they need.
				return;
			}

			options.Add(CreateEnterOption(__instance, state));
			eventOptions = options;
		}
		catch (Exception ex)
		{
			Log.Error($"[{ModInfo.Id}] Could not add the endless option: {ex}");
		}
	}

	private static bool IsOwnOption(EventOption option) => option.TextKey?.StartsWith("ENDLESS_MODE.", StringComparison.Ordinal) == true;

	private static EventOption CreateEnterOption(EventModel architect, RunState state)
	{
		int nextLoop = EndlessLoop.CompletedLoops(state) + 1;
		EndlessSettings settings = IsHostOrSolo
			? EndlessConfig.LocalSettings
			: EndlessLoop.GetModifier(state)?.Settings ?? EndlessSettings.Default;

		LocString title = new("events", EnterKey + ".title");
		LocString description = new("events", state.Players.Count > 1 ? EnterKey + ".description_mp" : EnterKey + ".description");
		description.Add("loop", nextLoop);
		description.Add("optional_reward", LoopRewards.OptionalRewardText(nextLoop, settings));

		EventOption option = new(architect, () => OnEnterChosen(architect), title, description, EnterKey, Array.Empty<IHoverTip>());
		// Proceed options run locally only; see the class comment.
		IsProceedSetter!.Invoke(option, [true]);
		return option;
	}

	private static Task OnEnterChosen(EventModel architect)
	{
		try
		{
			Player? owner = architect.Owner;
			if (owner?.RunState is not RunState state || !LocalContext.IsMe(owner) || !IsAtArchitect(state))
			{
				return Task.CompletedTask;
			}

			int loop = EndlessLoop.CompletedLoops(state);
			EnsureSession(state, loop);
			if (_declined || Votes.Contains(owner.NetId))
			{
				return Task.CompletedTask;
			}

			ShowLocalPage(state, architect, pendingOwnVote: true);
			RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(new EndlessVoteAction(owner, loop));
		}
		catch (Exception ex)
		{
			Log.Error($"[{ModInfo.Id}] Endless vote failed: {ex}");
		}

		return Task.CompletedTask;
	}

	// ---- Synchronized actions (run on every peer, in host order) ---------------------------------------------

	public static void OnVote(Player player, int loop)
	{
		if (player.RunState is not RunState state || !IsAtArchitect(state) || loop != EndlessLoop.CompletedLoops(state))
		{
			Log.Warn($"[{ModInfo.Id}] Ignored a stale endless vote from {player.NetId} for loop {loop}.");
			return;
		}

		EnsureSession(state, loop);
		if (_declined)
		{
			return;
		}

		Votes.Add(player.NetId);
		Log.Info($"[{ModInfo.Id}] Endless vote {Votes.Count}/{state.Players.Count} (player {player.NetId}).");
		bool everyone = state.Players.All(p => Votes.Contains(p.NetId));
		if (everyone)
		{
			_startRequested = true;
		}

		RefreshLocalPage(state);
		if (everyone && IsHostOrSolo && LocalContext.GetMe(state) is { } me)
		{
			RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(new EndlessStartAction(me, loop, EndlessConfig.LocalSettings));
		}
	}

	public static void OnDecline(Player player, int loop)
	{
		if (player.RunState is not RunState state || !IsAtArchitect(state) || loop != EndlessLoop.CompletedLoops(state))
		{
			return;
		}

		EnsureSession(state, loop);
		if (_startRequested)
		{
			return;
		}

		_declined = true;
		Log.Info($"[{ModInfo.Id}] Player {player.NetId} ended the run at the Architect; endless vote cancelled.");
		RefreshLocalPage(state);
	}

	public static void OnStart(Player host, int loop, EndlessSettings settings)
	{
		if (host.RunState is not RunState state || !IsAtArchitect(state) || loop != EndlessLoop.CompletedLoops(state))
		{
			Log.Warn($"[{ModInfo.Id}] Ignored a stale endless start for loop {loop}.");
			return;
		}

		EnsureSession(state, loop);
		if (_started)
		{
			return;
		}

		_started = true;
		_startRequested = true;
		RefreshLocalPage(state);
		EndlessLoop.Begin(state, settings);
	}

	// ---- Harmony: TheArchitect.WinRun prefix -----------------------------------------------------------------

	public static bool WinRunPrefix(TheArchitect __instance, ref Task __result)
	{
		try
		{
			Player? owner = __instance.Owner;
			if (owner?.RunState is not RunState state || !LocalContext.IsMe(owner) || !EndlessLoop.IsAvailable(state))
			{
				return true;
			}

			int loop = EndlessLoop.CompletedLoops(state);
			EnsureSession(state, loop);
			if (_startRequested || _started || EndlessLoop.IsTransitioning)
			{
				// Everyone already agreed to continue; ending the run now would leave the others stranded.
				__result = Task.CompletedTask;
				return false;
			}

			if (state.Players.Count > 1 && !_declined)
			{
				RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(new EndlessDeclineAction(owner, loop));
			}
		}
		catch (Exception ex)
		{
			Log.Error($"[{ModInfo.Id}] WinRun guard failed: {ex}");
		}

		return true;
	}

	// ---- Local page --------------------------------------------------------------------------------------------

	private static void RefreshLocalPage(RunState state)
	{
		if (LocalContext.GetMe(state) is not { } me || !Votes.Contains(me.NetId))
		{
			return;
		}

		if (RunManager.Instance.EventSynchronizer?.GetLocalEvent() is TheArchitect architect && !architect.IsFinished)
		{
			ShowLocalPage(state, architect, pendingOwnVote: false);
		}
	}

	private static void ShowLocalPage(RunState state, EventModel architect, bool pendingOwnVote)
	{
		List<EventOption> options = new();
		if (_startRequested || _started || state.Players.Count <= 1)
		{
			options.Add(LockedOption(architect, StartingKey, null));
		}
		else
		{
			if (CreateProceedOptionMethod!.Invoke(architect, null) is EventOption proceed)
			{
				options.Add(proceed);
			}

			if (_declined)
			{
				options.Add(LockedOption(architect, DeclinedKey, null));
			}
			else
			{
				int votes = Votes.Count + (pendingOwnVote ? 1 : 0);
				options.Add(LockedOption(architect, WaitingKey, d =>
				{
					d.Add("votes", votes);
					d.Add("players", state.Players.Count);
				}));
			}
		}

		SetEventStateMethod!.Invoke(architect, [architect.Description, options]);
	}

	private static EventOption LockedOption(EventModel architect, string key, Action<LocString>? fillDescription)
	{
		LocString title = new("events", key + ".title");
		LocString description = new("events", key + ".description");
		fillDescription?.Invoke(description);
		return new EventOption(architect, null, title, description, key, Array.Empty<IHoverTip>());
	}
}
