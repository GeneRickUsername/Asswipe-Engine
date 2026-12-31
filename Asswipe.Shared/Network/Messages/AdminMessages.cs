using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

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
