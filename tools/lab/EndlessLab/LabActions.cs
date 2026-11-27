using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Runs;

namespace EndlessLab;

/// <summary>Lab only: every peer jumps to the last act and walks into the Architect exactly like after the final boss.</summary>
public sealed class LabArchitectAction : GameAction
{
	private readonly Player _player;

	public LabArchitectAction(Player player) => _player = player;

	public override ulong OwnerId => _player.NetId;

	public override GameActionType ActionType => GameActionType.NonCombat;

	protected override Task ExecuteAction()
	{
		TaskHelper.RunSafely(Go());
		return Task.CompletedTask;
	}

	private static async Task Go()
	{
		RunManager manager = RunManager.Instance;
		RunState state = manager.DebugOnlyGetState()!;
		int last = state.Acts.Count - 1;
		if (state.CurrentActIndex != last)
		{
			await manager.EnterAct(last);
		}

		await manager.EnterNextAct();
	}

	public override INetAction ToNetAction() => new NetLabArchitectAction();
}

public struct NetLabArchitectAction : INetAction, IPacketSerializable
{
	public GameAction ToGameAction(Player player) => new LabArchitectAction(player);

	public void Serialize(PacketWriter writer) => writer.WriteInt(0);

	public void Deserialize(PacketReader reader) => reader.ReadInt();
}
