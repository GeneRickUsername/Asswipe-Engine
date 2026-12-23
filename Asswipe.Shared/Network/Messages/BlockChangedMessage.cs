using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>One cell of a block grid as it is now. A client gets the whole grid once, when it comes into view, and then these.</summary>
public struct BlockChangedMessage : INetworkMessage
{
    public uint GridNetId;
    public int X, Y, Z;
    /// <summary>The block's id; empty for an empty cell.</summary>
    public string Block;
    /// <summary>The side it sits against.</summary>
    public byte Facing;
    public bool Open;
    /// <summary>The sheets on it, or its seams (<see cref="Data.Blocks.BlockGrid.DetailAt"/>).</summary>
    public ushort Detail;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(GridNetId);
        writer.Put(X);
        writer.Put(Y);
        writer.Put(Z);
        writer.Put(Block ?? string.Empty);
        writer.Put(Facing);
        writer.Put(Open);
        writer.Put(Detail);
    }

    public void Deserialize(NetDataReader reader)
    {
        GridNetId = reader.GetUInt();
        X = reader.GetInt();
        Y = reader.GetInt();
        Z = reader.GetInt();
        Block = reader.GetString();
        Facing = reader.GetByte();
        Open = reader.GetBool();
        Detail = reader.GetUShort();
    }
}
