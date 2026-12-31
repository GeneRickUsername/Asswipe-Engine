using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>
/// Client to server: the sender's body died, or came back to life. Bodies are simulated by their player's client, so the
/// server would not know otherwise.
/// </summary>
public struct BodyStateMessage : INetworkMessage
{
    public const int MaxCause = 64;

    /// <summary>The body, in case the player has moved on to another by the time this arrives.</summary>
    public uint BodyNetId;
    public bool Dead;
    public string Cause;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(BodyNetId);
        writer.Put(Dead);
        writer.Put(Cause ?? string.Empty, MaxCause);
    }

    public void Deserialize(NetDataReader reader)
    {
        BodyNetId = reader.GetUInt();
        Dead = reader.GetBool();
        Cause = reader.GetString(MaxCause);
    }
}
