using Asswipe.Shared.Components.Inventory;
using System.Numerics;
using LiteNetLib.Utils;
using Silk.NET.Maths;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: "I moved this item there", already done on the client. Answered with an <see cref="ItemReplyMessage"/>.</summary>
public struct ItemActionMessage : INetworkMessage
{
    public uint Sequence;
    public uint Item;
    /// <summary>Who the client took it from: a body's network id, or 0 for the floor.</summary>
    public uint From;
    /// <summary>When it happened, in server time: the grab's time, and what its dice are made from.</summary>
    public TimeSpan At;
    public PlacementKind Kind;
    public uint Holder;
    public string Slot;
    public uint Hands;
    public int X, Y;
    public Vector3D<double> Position, Rest;
    public Vector3 Up;
    /// <summary>The item being drawn from the slot this one goes into (its own action follows), or 0.</summary>
    public uint Drawn;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Sequence);
        writer.Put(Item);
        writer.Put(From);
        writer.Put(NetworkClock.ToStep(At));
        writer.Put((byte)Kind);
        writer.Put(Holder);
        writer.Put(Slot ?? string.Empty);
        writer.Put(Hands);
        writer.Put(X);
        writer.Put(Y);
        foreach (var at in (ReadOnlySpan<Vector3D<double>>)[Position, Rest])
        {
            writer.Put(at.X);
            writer.Put(at.Y);
            writer.Put(at.Z);
        }
        writer.Put(Up.X);
        writer.Put(Up.Y);
        writer.Put(Up.Z);
        writer.Put(Drawn);
    }

    public void Deserialize(NetDataReader reader)
    {
        Sequence = reader.GetUInt();
        Item = reader.GetUInt();
        From = reader.GetUInt();
        At = NetworkClock.FromStep(reader.GetUInt());
        Kind = (PlacementKind)reader.GetByte();
        Holder = reader.GetUInt();
        Slot = reader.GetString();
        Hands = reader.GetUInt();
        X = reader.GetInt();
        Y = reader.GetInt();
        Position = new Vector3D<double>(reader.GetDouble(), reader.GetDouble(), reader.GetDouble());
        Rest = new Vector3D<double>(reader.GetDouble(), reader.GetDouble(), reader.GetDouble());
        Up = new Vector3(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
        Drawn = reader.GetUInt();
    }
}

/// <summary>Server to client: whether an item action stands. If not, the client puts the item where the server has it.</summary>
public struct ItemReplyMessage : INetworkMessage
{
    public uint Sequence;
    public uint Item;
    public bool Accepted;
    /// <summary>The placement's revision after the decision: anything older the client still receives is stale.</summary>
    public uint Revision;
    public string Reason;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Sequence);
        writer.Put(Item);
        writer.Put(Accepted);
        writer.Put(Revision);
        writer.Put(Reason ?? string.Empty);
    }

    public void Deserialize(NetDataReader reader)
    {
        Sequence = reader.GetUInt();
        Item = reader.GetUInt();
        Accepted = reader.GetBool();
        Revision = reader.GetUInt();
        Reason = reader.GetString();
    }
}

/// <summary>Server to everyone: two players grabbed one item, and these were their rolls.</summary>
public struct GrabContestMessage : INetworkMessage
{
    public uint First, Second;
    public int FirstRoll, SecondRoll;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(First);
        writer.Put(Second);
        writer.Put(FirstRoll);
        writer.Put(SecondRoll);
    }

    public void Deserialize(NetDataReader reader)
    {
        First = reader.GetUInt();
        Second = reader.GetUInt();
        FirstRoll = reader.GetInt();
        SecondRoll = reader.GetInt();
    }
}

/// <summary>Client to server: the player switched to this hand.</summary>
public struct ActiveHandMessage : INetworkMessage
{
    public byte Index;

    public void Serialize(NetDataWriter writer) => writer.Put(Index);
    public void Deserialize(NetDataReader reader) => Index = reader.GetByte();
}
