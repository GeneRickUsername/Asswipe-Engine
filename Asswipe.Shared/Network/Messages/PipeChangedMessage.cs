using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>One pipe part as it is now. A client gets all of a grid's pipes once, when it comes into view, and then these.</summary>
public struct PipeChangedMessage : INetworkMessage
{
    public uint GridNetId;
    public int X, Y, Z;
    /// <summary>The part's id; empty when it is gone.</summary>
    public string Part;
    public byte Carries, Ends, Facing;
    public bool On;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(GridNetId);
        writer.Put(X);
        writer.Put(Y);
        writer.Put(Z);
        writer.Put(Part ?? string.Empty);
        writer.Put(Carries);
        writer.Put(Ends);
        writer.Put(Facing);
        writer.Put(On);
    }

    public void Deserialize(NetDataReader reader)
    {
        GridNetId = reader.GetUInt();
        X = reader.GetInt();
        Y = reader.GetInt();
        Z = reader.GetInt();
        Part = reader.GetString();
        Carries = reader.GetByte();
        Ends = reader.GetByte();
        Facing = reader.GetByte();
        On = reader.GetBool();
    }
}
