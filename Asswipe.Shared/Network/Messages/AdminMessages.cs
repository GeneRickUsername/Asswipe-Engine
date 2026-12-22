using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: the admin password (sent as is; the connection is not encrypted).</summary>
public struct AdminLoginMessage : INetworkMessage
{
    public string Password;

    public void Serialize(NetDataWriter writer) => writer.Put(Password);
    public void Deserialize(NetDataReader reader) => Password = reader.GetString(128);
}

/// <summary>Server to client: whether this connection is an admin.</summary>
public struct AdminStatusMessage : INetworkMessage
{
    public bool Admin;

    public void Serialize(NetDataWriter writer) => writer.Put(Admin);
    public void Deserialize(NetDataReader reader) => Admin = reader.GetBool();
}

/// <summary>Client to server: an admin's spawn menu placing an entity.</summary>
public struct AdminSpawnMessage : INetworkMessage
{
    public string Prototype;
    public float X, Y, Z;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Prototype);
        writer.Put(X);
        writer.Put(Y);
        writer.Put(Z);
    }

    public void Deserialize(NetDataReader reader)
    {
        Prototype = reader.GetString(128);
        X = reader.GetFloat();
        Y = reader.GetFloat();
        Z = reader.GetFloat();
    }
}
