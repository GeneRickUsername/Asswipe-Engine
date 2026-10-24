using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

public struct AssignedPlayerEntityMessage : INetworkMessage
{
    public uint NetEntityId;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(NetEntityId);
    }

    public void Deserialize(NetDataReader reader)
    {
        NetEntityId = reader.GetUInt();
    }
}