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
            // Scale, then turn, then move, written out: each row of the turn is scaled and the place is the last row.
            var turn = Matrix4X4.CreateFromQuaternion(new Quaternion<double>(Rotation.X, Rotation.Y, Rotation.Z, Rotation.W));
            double x = Scale.X, y = Scale.Y, z = Scale.Z;
            var at = Position;
            return new Matrix4X4<double>(
                x * turn.M11, x * turn.M12, x * turn.M13, 0.0,
                y * turn.M21, y * turn.M22, y * turn.M23, 0.0,
                z * turn.M31, z * turn.M32, z * turn.M33, 0.0,
                at.X, at.Y, at.Z, 1.0);
        }
    }
}
