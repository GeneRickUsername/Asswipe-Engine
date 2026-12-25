using Asswipe.Shared.Data.Machines;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: the sender does something to a machine's board with what is in the active hand.</summary>
public struct BoardWorkMessage : INetworkMessage
{
    /// <summary>The machine or device, and what is in the active hand (0 for nothing).</summary>
    public uint Machine, Held;
    public BoardDeed Deed;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Machine);
        writer.Put(Held);
        writer.Put((byte)Deed.Act);
        writer.Put(Deed.A ?? string.Empty);
        writer.Put(Deed.B ?? string.Empty);
        writer.Put((sbyte)Deed.X);
        writer.Put((sbyte)Deed.Y);
        writer.Put((sbyte)Deed.Turn);
        writer.Put((sbyte)Deed.Hand);
    }

    public void Deserialize(NetDataReader reader)
    {
        Machine = reader.GetUInt();
        Held = reader.GetUInt();
        Deed = new BoardDeed((BoardAct)reader.GetByte(), reader.GetString(), reader.GetString(), reader.GetSByte(), reader.GetSByte(), reader.GetSByte(), reader.GetSByte());
    }
}
