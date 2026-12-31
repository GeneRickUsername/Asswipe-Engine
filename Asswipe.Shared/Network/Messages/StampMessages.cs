using System.Numerics;
using Asswipe.Shared.Components.Space;
using LiteNetLib.Utils;
using Silk.NET.Maths;

namespace Asswipe.Shared.Network.Messages;

public enum StampRequest : byte { Make, Go, Remove }

/// <summary>Client to server: an admin stamps a level into the world, goes to a stamp or takes one away.</summary>
public struct StampRequestMessage : INetworkMessage
{
    public StampRequest Request;
    /// <summary>The stamp it is about. When making one: the one it takes the place of, or 0.</summary>
    public uint Stamp;
    public LevelStampComponent What;
    /// <summary>Where it stands when it isn't counted from a body.</summary>
    public Vector3D<double> At;
    public Quaternion Turn;

    public readonly bool IsFinite => double.IsFinite(At.X + At.Y + At.Z + What.Latitude + What.Longitude + What.Height)
        && float.IsFinite(Turn.X + Turn.Y + Turn.Z + Turn.W + What.Heading + What.Pitch + What.Roll + What.Velocity.X + What.Velocity.Y + What.Velocity.Z);

    public void Serialize(NetDataWriter writer)
    {
        writer.Put((byte)Request);
        writer.Put(Stamp);
        if (Request != StampRequest.Make) return;
        writer.Put(What.Level);
        writer.Put(What.On);
        foreach (double d in new[] { What.Latitude, What.Longitude, What.Height, At.X, At.Y, At.Z }) writer.Put(d);
        foreach (float f in new[] { What.Heading, What.Pitch, What.Roll, What.Velocity.X, What.Velocity.Y, What.Velocity.Z, Turn.X, Turn.Y, Turn.Z, Turn.W }) writer.Put(f);
    }

    public void Deserialize(NetDataReader reader)
    {
        Request = (StampRequest)reader.GetByte();
        Stamp = reader.GetUInt();
        if (Request != StampRequest.Make) return;
        What = new LevelStampComponent { Level = reader.GetString(128), On = reader.GetString(64), Latitude = reader.GetDouble(), Longitude = reader.GetDouble(), Height = reader.GetDouble() };
        At = new Vector3D<double>(reader.GetDouble(), reader.GetDouble(), reader.GetDouble());
        (What.Heading, What.Pitch, What.Roll) = (reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
        What.Velocity = new Vector3(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
        Turn = new Quaternion(reader.GetFloat(), reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
    }
}

/// <summary>Server to client: what came of a <see cref="StampRequestMessage"/>.</summary>
public struct StampAnswerMessage : INetworkMessage
{
    public bool Done;
    public string Text;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Done);
        writer.Put(Text);
    }

    public void Deserialize(NetDataReader reader)
    {
        Done = reader.GetBool();
        Text = reader.GetString(256);
    }
}
