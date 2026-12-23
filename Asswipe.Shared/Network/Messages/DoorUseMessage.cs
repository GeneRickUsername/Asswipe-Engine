using Asswipe.Shared.Data.Blocks;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: the sender opened or shut a door.</summary>
public struct DoorUseMessage : INetworkMessage
{
    public uint GridNetId;
    public BlockCell Cell;
    public bool Open;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(GridNetId);
        writer.Put(Cell.X);
        writer.Put(Cell.Y);
        writer.Put(Cell.Z);
        writer.Put(Open);
    }

    public void Deserialize(NetDataReader reader)
    {
        GridNetId = reader.GetUInt();
        Cell = new BlockCell(reader.GetInt(), reader.GetInt(), reader.GetInt());
        Open = reader.GetBool();
    }
}
