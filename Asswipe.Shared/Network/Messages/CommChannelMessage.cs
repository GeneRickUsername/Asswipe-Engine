using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: put the comm unit I wear on this channel. 0 turns it off.</summary>
public struct CommChannelMessage : INetworkMessage
{
    public byte Channel;

    public void Serialize(NetDataWriter writer) => writer.Put(Channel);
    public void Deserialize(NetDataReader reader) => Channel = reader.GetByte();
}
