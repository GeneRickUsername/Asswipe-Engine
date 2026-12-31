using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: how hard the sender's body breathes. The server works out what that does to the room.</summary>
public struct BreathMessage : INetworkMessage
{
    public uint BodyNetId;
    /// <summary>Litres a minute its lungs would take in from good air.</summary>
    public float Wants;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(BodyNetId);
        writer.Put(Wants);
    }

    public void Deserialize(NetDataReader reader)
    {
        BodyNetId = reader.GetUInt();
        Wants = reader.GetFloat();
    }
}
