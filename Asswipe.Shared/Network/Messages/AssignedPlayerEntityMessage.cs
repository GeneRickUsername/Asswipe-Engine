using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

public struct AssignedPlayerEntityMessage : INetworkMessage
{
    public uint NetEntityId;
    /// <summary>A ghost has no entity on the server (<see cref="NetEntityId"/> 0).</summary>
    public PlayerRole Role;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(NetEntityId);
        writer.Put((byte)Role);
    }

    public void Deserialize(NetDataReader reader)
    {
        NetEntityId = reader.GetUInt();
        Role = (PlayerRole)reader.GetByte();
    }
}