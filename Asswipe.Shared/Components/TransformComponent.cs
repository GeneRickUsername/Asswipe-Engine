using System.Numerics;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components;

public struct TransformComponent : IComponent
{
    /// <summary>Where it is, as floats from the middle of its patch. For something with a parent: from the parent.</summary>
    [YamlIgnore] public PatchPlace Place;
    public Quaternion Rotation;
    public Vector3 Scale;

    [YamlIgnore] public PatchMatrix WorldPlace;

    /// <summary><see cref="Place"/>, counted from the middle of the world.</summary>
    [StandsFor(nameof(Place))]
    public Vector3D<double> Position
    {
        readonly get => Place.World;
        set => Place = PatchPlace.Of(value);
    }

    /// <summary><see cref="WorldPlace"/>, counted from the middle of the world.</summary>
    [StandsFor(nameof(WorldPlace))]
    public Matrix4X4<double> WorldMatrix
    {
        readonly get => WorldPlace.World;
        set => WorldPlace = PatchMatrix.Of(value);
    }

    public TransformComponent()
    {
        Position = Vector3D<double>.Zero;
        Rotation = Quaternion.Identity;
        Scale = Vector3.One;
        WorldMatrix = Matrix4X4<double>.Identity;
    }

    public readonly Matrix4X4<double> LocalMatrix
    {
        get
        {
            // Direct inline quaternion-to-matrix + scale + translation (avoids generic Matrix4X4.CreateFromQuaternion overhead across 20k+ bones/frame).
            double qx = Rotation.X, qy = Rotation.Y, qz = Rotation.Z, qw = Rotation.W;
            double xx = qx * qx, yy = qy * qy, zz = qz * qz;
            double xy = qx * qy, xz = qx * qz, yz = qy * qz;
            double wx = qw * qx, wy = qw * qy, wz = qw * qz;
            double sx = Scale.X, sy = Scale.Y, sz = Scale.Z;
            var at = Position;
            return new Matrix4X4<double>(
                sx * (1.0 - 2.0 * (yy + zz)), sx * (2.0 * (xy + wz)),       sx * (2.0 * (xz - wy)),       0.0,
                sy * (2.0 * (xy - wz)),       sy * (1.0 - 2.0 * (xx + zz)), sy * (2.0 * (yz + wx)),       0.0,
                sz * (2.0 * (xz + wy)),       sz * (2.0 * (yz - wx)),       sz * (1.0 - 2.0 * (xx + yy)), 0.0,
                at.X,                         at.Y,                         at.Z,                         1.0);
        }
    }
}
