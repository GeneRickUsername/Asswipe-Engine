using Asswipe.Shared.Data.Spills;
using LiteNetLib.Utils;
using Silk.NET.Maths;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: the sender worked on something with what is in hand since the last one.</summary>
public struct BuildWorkMessage : INetworkMessage
{
    public uint Held;
    public uint Grid, Item;
    public SpillCell Cell;
    public byte Side, Edge, Turn;
    public Vector3D<double> Point;
    public float Yaw, Seconds;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Held);
        writer.Put(Grid);
        writer.Put(Item);
        writer.Put(Cell.X);
        writer.Put(Cell.Y);
        writer.Put(Cell.Z);
        writer.Put(Side);
        writer.Put(Edge);
        writer.Put(Turn);
        writer.Put(Point.X);
        writer.Put(Point.Y);
        writer.Put(Point.Z);
        writer.Put(Yaw);
        writer.Put(Seconds);
    }

    public void Deserialize(NetDataReader reader)
    {
        Held = reader.GetUInt();
        Grid = reader.GetUInt();
        Item = reader.GetUInt();
        Cell = new SpillCell(reader.GetInt(), reader.GetInt(), reader.GetInt());
        Side = reader.GetByte();
        Edge = reader.GetByte();
        Turn = reader.GetByte();
        Point = new Vector3D<double>(reader.GetDouble(), reader.GetDouble(), reader.GetDouble());
        Yaw = reader.GetFloat();
        Seconds = reader.GetFloat();
    }
}

/// <summary>Client to server: the sender put the stack in hand on another one.</summary>
public struct StackMergeMessage : INetworkMessage
{
    public uint Held, Into;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Held);
        writer.Put(Into);
    }

    public void Deserialize(NetDataReader reader)
    {
        Held = reader.GetUInt();
        Into = reader.GetUInt();
    }
}
