using System.Numerics;
using Asswipe.Shared.Components;
using LiteNetLib.Utils;
using Silk.NET.Maths;

namespace Asswipe.Shared.Network.Messages;

/// <summary>Client to server: where the player's ghost is and looks. Its hands follow from that.</summary>
public struct GhostPoseMessage : INetworkMessage
{
    public Vector3D<double> Position;
    public Quaternion Rotation;

    public readonly bool IsFinite => double.IsFinite(Position.X) && double.IsFinite(Position.Y) && double.IsFinite(Position.Z) &&
        float.IsFinite(Rotation.LengthSquared()) && Rotation.LengthSquared() > 1e-6f;

    public void Serialize(NetDataWriter writer)
    {
        writer.Put(Position.X);
        writer.Put(Position.Y);
        writer.Put(Position.Z);
        writer.Put(Rotation.X);
        writer.Put(Rotation.Y);
        writer.Put(Rotation.Z);
        writer.Put(Rotation.W);
    }

    public void Deserialize(NetDataReader reader)
    {
        Position = new Vector3D<double>(reader.GetDouble(), reader.GetDouble(), reader.GetDouble());
        Rotation = new Quaternion(reader.GetFloat(), reader.GetFloat(), reader.GetFloat(), reader.GetFloat());
    }
}
