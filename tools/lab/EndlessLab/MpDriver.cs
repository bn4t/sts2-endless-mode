using EndlessMode;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Runs;

namespace EndlessLab;

/// <summary>
/// Two local clients (--fastmp host/join), both running this driver. The host jumps the party to the Architect with
/// networked console commands (they run through the synchronized action queue), both players vote for endless, and
/// the run loops. Then a Test Subject fight checks scaling (including revives) on both peers, and the party loops a
/// second time. run_mplab.sh compares the two logs.
/// </summary>
internal static class MpDriver
{
	private static string _role = "host";
	private static bool IsHost => _role == "host";
	private static int _phase;
	private static ulong _phaseSince;
	private static ulong _lastTick;
	private static bool _ready;
	private static int _kills;

	public static string Role => _role;

	public static void Start(string role)
	{
		_role = role;
		if (Engine.GetMainLoop() is SceneTree tree)
		{
			tree.ProcessFrame += OnFrame;
		}

		Info("mp driver started");
	}

	public static void Info(string text) => Log.Info($"[EndlessLab][{_role}] {text}");

	private static void Fail(string text) => Log.Error($"[EndlessLab][{_role}] LAB-FAIL {text}");

	private static void Next(int phase)
	{
		_phase = phase;
		_phaseSince = Time.GetTicksMsec();
	}

	private static bool Waited(ulong ms) => Time.GetTicksMsec() - _phaseSince >= ms;

	private static void OnFrame()
	{
		ulong now = Time.GetTicksMsec();
		if (now - _lastTick < 500)
		{
			return;
		}

		_lastTick = now;
		try
		{
			Tick();
		}
		catch (Exception ex)
		{
			Fail($"tick: {ex}");
		}
	}

	private static void Send(string command)
	{
		RunState? state = RunManager.Instance.DebugOnlyGetState();
		Player? me = state == null ? null : LocalContext.GetMe(state);
		if (me == null)
		{
			Fail($"cannot send '{command}': no local player");
			return;
		}

		Info($"console: {command}");
		RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(new ConsoleCmdGameAction(me, command, false));
	}

	private static void GoToArchitect()
	{
		if (RunManager.Instance.DebugOnlyGetState() is { } state && LocalContext.GetMe(state) is { } me)
		{
			Info("going to the Architect");
			RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(new LabArchitectAction(me));
		}
	}

	private static bool _ftuesOff;
	private static int _endTurnRound = -1;

	/// <summary>Both players end every turn, so the enemy side (Test Subject revives) gets to act.</summary>
	private static void EndTurnIfPossible(RunState state)
	{
		if (CombatManager.Instance.DebugOnlyGetState() is not { } combat
			|| RunManager.Instance.ActionQueueSynchronizer.CombatState != ActionSynchronizerCombatState.PlayPhase
			|| LocalContext.GetMe(state) is not { } me
			|| CombatManager.Instance.IsPlayerReadyToEndTurn(me)
			|| _endTurnRound == combat.RoundNumber)
		{
			return;
		}

		_endTurnRound = combat.RoundNumber;
		RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(new EndPlayerTurnAction(me, me.PlayerCombatState?.TurnNumber ?? combat.RoundNumber));
	}

	private static void Tick()
	{
		if (!_ftuesOff && SaveManager.Instance != null)
		{
			// A fresh profile's combat tutorial throws in headless mode and kills the combat turn loop.
			_ftuesOff = true;
			SaveManager.Instance.SetFtuesEnabled(false);
		}

		RunState? state = RunManager.Instance?.DebugOnlyGetState();
		if (state == null)
		{
			DriveLobby();
			return;
		}

		int loops = EndlessLoop.CompletedLoops(state);
		switch (_phase)
		{
			case 0:
				Info($"run started: players={state.Players.Count} seed={state.Rng.StringSeed}");
				Next(1);
				break;
			case 1 when IsHost && Waited(6000):
				GoToArchitect();
				Next(3);
				break;
			case 1 or 2 or 3 when !IsHost && loops >= 1:
			case 3 when IsHost && loops >= 1 && !EndlessLoop.IsTransitioning && Waited(1000):
				Next(4);
				break;
			case 4 when loops == 1 && !EndlessLoop.IsTransitioning && state.CurrentRoom is { IsVictoryRoom: false } && Waited(5000):
				if (IsHost)
				{
					Send("fight TEST_SUBJECT_BOSS");
				}

				Next(5);
				break;
			case 5 when CombatManager.Instance.IsInProgress && Waited(4000):
				LogEnemies("fight start");
				Next(6);
				break;
			case 6 when Waited(3000):
				if (CombatManager.Instance.IsInProgress)
				{
					EndTurnIfPossible(state);
					LogEnemies($"before kill {_kills + 1}");
					if (IsHost && _kills < 8 && CombatManager.Instance.DebugOnlyGetState()?.Enemies.Any(e => e.IsAlive) == true)
					{
						_kills++;
						Send("kill all");
					}

					_phaseSince = Time.GetTicksMsec();
				}
				else
				{
					Info("combat over");
					Next(7);
				}

				break;
			case 7 when IsHost && Waited(4000):
				GoToArchitect();
				Next(9);
				break;
			case 7 or 8 or 9 when loops >= 2 && !EndlessLoop.IsTransitioning && state.CurrentRoom is { IsVictoryRoom: false }:
				Info($"LAB-DONE loops={loops}");
				Next(10);
				break;
			case 10 when Waited(8000):
				LabDriver.Quit(0);
				break;
		}
	}

	private static void LogEnemies(string label)
	{
		if (CombatManager.Instance.DebugOnlyGetState() is not { } combat || RunManager.Instance.DebugOnlyGetState() is not { } state)
		{
			return;
		}

		EndlessRunModifier? m = EndlessLoop.GetModifier(state);
		Info($"ENEMIES {label} loop={m?.Loop ?? 0} hpx={m?.ToughnessMultiplier ?? 1m} [{string.Join(", ", combat.Enemies.Select(e => $"{e.Monster?.Id.Entry} {e.CurrentHp}/{e.MaxHp} alive={e.IsAlive}"))}]");
	}

	private static void DriveLobby()
	{
		if (_ready || (Engine.GetMainLoop() as SceneTree)?.Root is not { } root || FindNode<NCharacterSelectScreen>(root) is not { Lobby: { } lobby })
		{
			return;
		}

		if (IsHost)
		{
			if (lobby.Players.Count >= 2 && lobby.Players.All(p => p.id == lobby.LocalPlayer.id || p.isReady))
			{
				lobby.SetReady(true);
				_ready = true;
				Info($"host ready with {lobby.Players.Count} players");
			}
		}
		else
		{
			lobby.SetReady(true);
			_ready = true;
			Info("client ready");
		}
	}

	/// <summary>Architect page shown: vote (the client a few seconds after the host, to exercise the waiting page).</summary>
	public static void OnArchitectPage(EventOption enter, RunState state, int loops)
	{
		TaskHelper.RunSafely(VoteLater(enter, state, loops));
	}

	private static async Task VoteLater(EventOption enter, RunState state, int loops)
	{
		await Frames.Wait(IsHost ? 60 : 300);
		Info($"voting endless at loop {loops}");
		await enter.Chosen();
		EventModel? local = RunManager.Instance.EventSynchronizer.GetLocalEvent();
		Info($"after vote page=[{string.Join(", ", local?.CurrentOptions.Select(o => $"{o.TextKey}{(o.IsLocked ? "(locked)" : "")}") ?? [])}]");
	}

	private static T? FindNode<T>(Node node) where T : Node
	{
		if (node is T match)
		{
			return match;
		}

		foreach (Node child in node.GetChildren())
		{
			if (FindNode<T>(child) is { } found)
			{
				return found;
			}
		}

		return null;
	}
}
