using System.Collections.Concurrent;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network;

public static class PacketQueue
{
    // Store raw packet type and copied binary data safely across threads
    public readonly struct QueuedPacket
    {
        public readonly byte PacketType;
        public readonly byte[] Data;

        public QueuedPacket(byte packetType, NetDataReader reader)
        {
            PacketType = packetType;
            // Copy remaining bytes from the current reader position safely across threads
            Data = new byte[reader.AvailableBytes];
            Buffer.BlockCopy(reader.RawData, reader.Position, Data, 0, Data.Length);
        }
    }

    private static readonly ConcurrentQueue<QueuedPacket> Queue = new();

    public static void Enqueue(byte packetType, NetDataReader reader)
    {
        Queue.Enqueue(new QueuedPacket(packetType, reader));
    }

    public static bool TryDequeue(out QueuedPacket packet)
    {
        return Queue.TryDequeue(out packet);
    }
}