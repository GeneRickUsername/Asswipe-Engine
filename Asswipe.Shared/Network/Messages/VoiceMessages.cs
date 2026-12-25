using Silk.NET.Maths;
using System.Numerics;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: 20 ms of what the player says. Sent unreliable; the listeners put it back in order.</summary>
public struct VoiceMessage : INetworkMessage
{
    /// <summary>Goes up by one per message sent, and wraps.</summary>
    public ushort Sequence;
    /// <summary>The speaker pauses after this one.</summary>
    public bool Last;
    /// <summary>The client's own view: it is a ghost, or its body has died. It can only make fewer people hear it.</summary>
    public bool Ghost;
    /// <summary>Its mouth is under water with nothing over it.</summary>
    public bool Wet;
    /// <summary>Where a ghost speaks from (nothing else on the server knows). Ignored for the living.</summary>
    public Vector3D<double> Position;
    /// <summary>Opus, mono.</summary>
    public byte[] Data;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Sequence);
        writer.Put((byte)((Last ? 1 : 0) | (Ghost ? 2 : 0) | (Wet ? 4 : 0)));
        if (Ghost) VoiceWire.Put(writer, Position);
        writer.PutBytesWithLength(Data);
    }

    public void Deserialize(NetDataReader reader)
    {
        Sequence = reader.GetUShort();
        byte flags = reader.GetByte();
        Last = (flags & 1) != 0;
        Ghost = (flags & 2) != 0;
        Wet = (flags & 4) != 0;
        if (Ghost) Position = VoiceWire.GetVector(reader);
        Data = reader.GetBytesWithLength();
    }
}

/// <summary>Server to client: someone it may hear said this.</summary>
public struct HeardVoiceMessage : INetworkMessage
{
    /// <summary>Tells speakers apart; the same for as long as they are connected.</summary>
    public int Speaker;
    /// <summary>The body it comes from, or 0 for a ghost.</summary>
    public uint BodyNetId;
    /// <summary>It is heard through a comm unit, which <see cref="BodyNetId"/> then holds or wears, and which carries this far (m). 0 when it is
    /// heard as it is.</summary>
    public float Comm;
    /// <summary>Where it was said: a ghost's place, or the body's in case it hasn't arrived here.</summary>
    public Vector3D<double> Position;
    public ushort Sequence;
    public bool Last;
    /// <summary>It was said under water.</summary>
    public bool Wet;
    public byte[] Data;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Speaker);
        writer.Put(BodyNetId);
        VoiceWire.Put(writer, Position);
        writer.Put(Sequence);
        writer.Put(Last);
        writer.Put(Wet);
        writer.Put(Comm);
        writer.PutBytesWithLength(Data);
    }

    public void Deserialize(NetDataReader reader)
    {
        Speaker = reader.GetInt();
        BodyNetId = reader.GetUInt();
        Position = VoiceWire.GetVector(reader);
        Sequence = reader.GetUShort();
        Last = reader.GetBool();
        Wet = reader.GetBool();
        Comm = reader.GetFloat();
        Data = reader.GetBytesWithLength();
    }
}

internal static class VoiceWire
{
    public static void Put(NetDataWriter writer, Vector3D<double> v)
    {
        writer.Put(v.X);
        writer.Put(v.Y);
        writer.Put(v.Z);
    }

    public static Vector3D<double> GetVector(NetDataReader reader) => new(reader.GetDouble(), reader.GetDouble(), reader.GetDouble());
}
