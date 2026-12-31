using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

public struct AssignedPlayerEntityMessage : INetworkMessage
{
    public uint NetEntityId;
    /// <summary>For a ghost, <see cref="NetEntityId"/> is the id of its server-side body: the client uses it for its own ghost.</summary>
    public PlayerRole Role;
    /// <summary>The admin ghost's bag, or 0.</summary>
    public uint Bag;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(NetEntityId);
        writer.Put((byte)Role);
        writer.Put(Bag);
    }

    public void Deserialize(NetDataReader reader)
    {
        NetEntityId = reader.GetUInt();
        Role = (PlayerRole)reader.GetByte();
        Bag = reader.GetUInt();
    }
}