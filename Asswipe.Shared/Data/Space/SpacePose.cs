using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Space;

/// <summary>Where one space lies in another right now: takes a point of the one to the coordinates of the other.</summary>
public readonly record struct SpacePose(Vector3D<double> Offset, Quaternion<double> Turn)
{
    public static readonly SpacePose Same = new(default, Quaternion<double>.Identity);

    /// <summary>The turn alone, for directions.</summary>
    public Quaternion TurnFloat => new((float)Turn.X, (float)Turn.Y, (float)Turn.Z, (float)Turn.W);

    public Matrix4X4<double> Matrix => Matrix4X4.CreateFromQuaternion(Turn) * Matrix4X4.CreateTranslation(Offset);

    public SpacePose Back
    {
        get
        {
            var back = Quaternion<double>.Conjugate(Turn);
            return new(-Vector3D.Transform(Offset, back), back);
        }
    }

    public Vector3D<double> Of(in Vector3D<double> point) => Offset + Vector3D.Transform(point, Turn);

    /// <summary>This one first, and then the other.</summary>
    public SpacePose Then(in SpacePose next) => new(next.Of(Offset), Quaternion<double>.Normalize(next.Turn * Turn));
}
