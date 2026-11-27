using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;

namespace EndlessMode;

// The Architect decision runs through the host-ordered action queue, exactly like the vanilla act-change vote.
// Every peer executes these actions in the same order, so the loop starts at the same point everywhere and
// with the host's settings. Mod INetAction types are registered automatically by the game.

/// <summary>A player votes to continue into the next endless loop.</summary>
public sealed class EndlessVoteAction : GameAction
{
	private readonly Player _player;

	public EndlessVoteAction(Player player, int loop)
	{
		_player = player;
		Loop = loop;
	}

	public int Loop { get; }

	public override ulong OwnerId => _player.NetId;

	public override GameActionType ActionType => GameActionType.NonCombat;

	protected override Task ExecuteAction()
	{
		ArchitectFlow.OnVote(_player, Loop);
		return Task.CompletedTask;
	}

	public override INetAction ToNetAction() => new NetEndlessVoteAction { loop = Loop };

	public override string ToString() => $"{nameof(EndlessVoteAction)} {_player.NetId} loop {Loop}";
}

public struct NetEndlessVoteAction : INetAction, IPacketSerializable
{
	public int loop;

	public GameAction ToGameAction(Player player) => new EndlessVoteAction(player, loop);

	public void Serialize(PacketWriter writer) => writer.WriteInt(loop);

	public void Deserialize(PacketReader reader) => loop = reader.ReadInt();

	public override string ToString() => $"{nameof(NetEndlessVoteAction)} loop {loop}";
}

/// <summary>A player ended the run at the Architect instead, so the endless vote can't succeed.</summary>
public sealed class EndlessDeclineAction : GameAction
{
	private readonly Player _player;

	public EndlessDeclineAction(Player player, int loop)
	{
		_player = player;
		Loop = loop;
	}

	public int Loop { get; }

	public override ulong OwnerId => _player.NetId;

	public override GameActionType ActionType => GameActionType.NonCombat;

	protected override Task ExecuteAction()
	{
		ArchitectFlow.OnDecline(_player, Loop);
		return Task.CompletedTask;
	}

	public override INetAction ToNetAction() => new NetEndlessDeclineAction { loop = Loop };

	public override string ToString() => $"{nameof(EndlessDeclineAction)} {_player.NetId} loop {Loop}";
}

public struct NetEndlessDeclineAction : INetAction, IPacketSerializable
{
	public int loop;

	public GameAction ToGameAction(Player player) => new EndlessDeclineAction(player, loop);

	public void Serialize(PacketWriter writer) => writer.WriteInt(loop);

	public void Deserialize(PacketReader reader) => loop = reader.ReadInt();

	public override string ToString() => $"{nameof(NetEndlessDeclineAction)} loop {loop}";
}

/// <summary>Sent by the host once everyone voted: start the loop with these settings.</summary>
public sealed class EndlessStartAction : GameAction
{
	private readonly Player _player;

	public EndlessStartAction(Player player, int loop, EndlessSettings settings)
	{
		_player = player;
		Loop = loop;
		Settings = settings.Normalized();
	}

	public int Loop { get; }

	public EndlessSettings Settings { get; }

	public override ulong OwnerId => _player.NetId;

	public override GameActionType ActionType => GameActionType.NonCombat;

	protected override Task ExecuteAction()
	{
		ArchitectFlow.OnStart(_player, Loop, Settings);
		return Task.CompletedTask;
	}

	public override INetAction ToNetAction() => new NetEndlessStartAction
	{
		loop = Loop,
		spearPercent = Settings.SpearPercent,
		shieldPercent = Settings.ShieldPercent,
		rewardFlags = Settings.RewardFlags,
	};

	public override string ToString() => $"{nameof(EndlessStartAction)} {_player.NetId} loop {Loop} {Settings}";
}

public struct NetEndlessStartAction : INetAction, IPacketSerializable
{
	public int loop;
	public int spearPercent;
	public int shieldPercent;
	public int rewardFlags;

	public GameAction ToGameAction(Player player) => new EndlessStartAction(player, loop, new EndlessSettings(spearPercent, shieldPercent, rewardFlags));

	public void Serialize(PacketWriter writer)
	{
		writer.WriteInt(loop);
		writer.WriteInt(spearPercent);
		writer.WriteInt(shieldPercent);
		writer.WriteInt(rewardFlags);
	}

	public void Deserialize(PacketReader reader)
	{
		loop = reader.ReadInt();
		spearPercent = reader.ReadInt();
		shieldPercent = reader.ReadInt();
		rewardFlags = reader.ReadInt();
	}

	public override string ToString() => $"{nameof(NetEndlessStartAction)} loop {loop}";
}
