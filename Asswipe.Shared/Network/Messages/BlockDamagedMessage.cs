using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>How whole one block of a grid is now.</summary>
public struct BlockDamagedMessage : INetworkMessage
{
    public uint GridNetId;
    public int X, Y, Z;
    /// <summary>0..1.</summary>
    public float Integrity;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(GridNetId);
        writer.Put(X);
        writer.Put(Y);
        writer.Put(Z);
        writer.Put(Integrity);
    }

    public void Deserialize(NetDataReader reader)
    {
        GridNetId = reader.GetUInt();
        X = reader.GetInt();
        Y = reader.GetInt();
        Z = reader.GetInt();
        Integrity = reader.GetFloat();
    }
}
