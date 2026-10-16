using System.Numerics;

using Asswipe.Engine;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components;

public struct TransformComponent : IComponent
{
    public Vector3D<double> Position;
    public Quaternion Rotation;
    public Vector3 Scale;

    public Matrix4X4<double> WorldMatrix;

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
