using Silk.NET.Maths;
using System.Numerics;
using LiteNetLib.Utils;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: the sender drew the tool in hand over a surface since the last one.</summary>
public struct CleaningStrokeMessage : INetworkMessage
{
    public uint Tool;
    public Vector3D<double> From, To;
    public Vector3 Normal;
    public bool Starts;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Tool);
        foreach (var v in new[] { From, To }) { writer.Put(v.X); writer.Put(v.Y); writer.Put(v.Z); }
        writer.Put(Normal.X); writer.Put(Normal.Y); writer.Put(Normal.Z);
        writer.Put(Starts);
    }

    public void Deserialize(NetDataReader reader)
    {
        Tool = reader.GetUInt();
        From = Read(reader);
        To = Read(reader);
        Normal = new Vector3(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
        Starts = reader.GetBool();
    }

    private static Vector3D<double> Read(NetDataReader reader) => new(reader.GetDouble(), reader.GetDouble(), reader.GetDouble());
}

/// <summary>Client to server: the sender used the tool in hand on something that holds fluids.</summary>
public struct VesselExchangeMessage : INetworkMessage
{
    public uint Tool, Target;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Tool);
        writer.Put(Target);
    }

    public void Deserialize(NetDataReader reader)
    {
        Tool = reader.GetUInt();
        Target = reader.GetUInt();
    }
}
