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
            // Convert float Scale to Vector3D<double>
            Vector3D<double> scaleD = new(Scale.X, Scale.Y, Scale.Z);
            // Create rotation matrix directly from Quaternion using Silk.NET's Matrix4X4.CreateFromQuaternion
            Matrix4X4<double> rotationMatrix = Matrix4X4.CreateFromQuaternion(new Quaternion<double>(Rotation.X, Rotation.Y, Rotation.Z, Rotation.W));
            return Matrix4X4.CreateScale(scaleD) * rotationMatrix * Matrix4X4.CreateTranslation(Position);
        }
    }
}
