using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>A reaction runs in a room. Each client works out what it does to its own body.</summary>
public struct ReactionMessage : INetworkMessage
{
    public uint GridNetId;
    public int X, Y, Z;
    public string Reaction;
    public float Seconds, Temperature, Pressure;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(GridNetId);
        writer.Put(X);
        writer.Put(Y);
        writer.Put(Z);
        writer.Put(Reaction ?? string.Empty);
        writer.Put(Seconds);
        writer.Put(Temperature);
        writer.Put(Pressure);
    }

    public void Deserialize(NetDataReader reader)
    {
        GridNetId = reader.GetUInt();
        X = reader.GetInt();
        Y = reader.GetInt();
        Z = reader.GetInt();
        Reaction = reader.GetString();
        Seconds = reader.GetFloat();
        Temperature = reader.GetFloat();
        Pressure = reader.GetFloat();
    }
}
