using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: asks for the server's time. <see cref="Sent"/> is the client's own clock and comes back untouched.</summary>
public struct ClockRequestMessage : INetworkMessage
{
    public TimeSpan Sent;

    public void Serialize(NetDataWriter writer) => writer.Put(Sent.Ticks);
    public void Deserialize(NetDataReader reader) => Sent = new TimeSpan(reader.GetLong());
}

/// <summary>Server to client: the answer. The server's time is the stamp every message carries.</summary>
public struct ClockReplyMessage : INetworkMessage
{
    public TimeSpan Sent;
    /// <summary><see cref="NetworkClock.RollSeed"/>.</summary>
    public uint RollSeed;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Sent.Ticks);
        writer.Put(RollSeed);
    }

    public void Deserialize(NetDataReader reader)
    {
        Sent = new TimeSpan(reader.GetLong());
        RollSeed = reader.GetUInt();
    }
}
