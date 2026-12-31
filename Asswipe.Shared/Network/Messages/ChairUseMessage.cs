using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: the sender wants to sit in a chair (its net id), or to get up (0).</summary>
public struct ChairUseMessage : INetworkMessage
{
    public uint Chair;

    public void Serialize(NetDataWriter writer) => writer.Put(Chair);

    public void Deserialize(NetDataReader reader) => Chair = reader.GetUInt();
}
