using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>What a player is: in a body, or a ghost of either kind.</summary>
public enum PlayerRole : byte { Body, Ghost, AdminGhost }

public enum RoleRequest : byte { Ghost, AdminGhost, Possess, Respawn }

/// <summary>Client to server: the <c>ghost</c>, <c>aghost</c>, <c>possess</c> and <c>respawn</c> commands.</summary>
public struct RoleRequestMessage : INetworkMessage
{
    public RoleRequest Request;
    /// <summary>Possess: the NetEntity id of what to take.</summary>
    public uint Target;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put((byte)Request);
        writer.Put(Target);
    }

    public void Deserialize(NetDataReader reader)
    {
        Request = (RoleRequest)reader.GetByte();
        Target = reader.GetUInt();
    }
}

/// <summary>Server to client: why a <see cref="RoleRequestMessage"/> was not done.</summary>
public struct RoleRefusedMessage : INetworkMessage
{
    public string Reason;

    public void Serialize(NetDataWriter writer) => writer.Put(Reason);
    public void Deserialize(NetDataReader reader) => Reason = reader.GetString(128);
}
