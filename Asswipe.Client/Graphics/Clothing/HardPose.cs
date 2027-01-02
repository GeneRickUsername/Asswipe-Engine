using System.Numerics;
using Asswipe.Client.Graphics.Creatures;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Graphics.Clothing;

/// <summary>Where a hard part is on a bone. The numbers are in meters on the body at rest, in the directions of the bone.</summary>
public readonly record struct HardPose(string Bone, Vector3 Offset, Quaternion Rotation)
{
    public static HardPose Of(HardPart part) => new(part.Bone, part.Offset, Safe(part.Rotation));

    private static Quaternion Safe(Quaternion q) => q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity;

    /// <summary>The same place on the other side of the body. The model is not turned inside out, so one with a left and a right needs its own.</summary>
    public HardPose Mirrored(ClothBody body)
    {
        string other = CreatureMesh.OtherSide(Bone);
        var (at, turn) = Resting(body);
        // A mirror across X keeps X of the axis of a turn, and turns the other two round.
        return From(body, other, at with { X = -at.X }, new Quaternion(turn.X, -turn.Y, -turn.Z, turn.W));
    }

    /// <summary>The place on the body at rest.</summary>
    public (Vector3 At, Quaternion Turn) Resting(ClothBody body)
    {
        var rest = body.Rest(Bone);
        var turn = body.RestTurn(Bone);
        return (rest.Translation + Vector3.Transform(Offset, turn), Quaternion.Normalize(turn * Rotation));
    }

    public static HardPose From(ClothBody body, string bone, Vector3 at, Quaternion turn)
    {
        var rest = body.Rest(bone);
        var back = Quaternion.Conjugate(body.RestTurn(bone));
        return new HardPose(bone, Vector3.Transform(at - rest.Translation, back), Quaternion.Normalize(back * turn));
    }

    /// <summary>The place in the world, by where the bone is, and how much bigger the wearer is than the body at rest.</summary>
    public (Vector3D<double> At, Quaternion Turn, float Size) In(in Matrix4X4<double> bone, ClothBody? body)
    {
        var turn = BoneColliderMath.ExtractRotation(bone);
        float size = body == null ? 1f : SizeOf(bone, body, Bone);
        return (bone.GetTranslation() + Vector3.Transform(Offset * size, turn).ToDouble(), Quaternion.Normalize(turn * Rotation), size);
    }

    /// <summary>How much bigger a wearer is than the body at rest, by one of the bones.</summary>
    public static float SizeOf(in Matrix4X4<double> world, ClothBody body, string bone) => MathF.Max(1e-4f, Length(world.ToFloat()) / MathF.Max(1e-6f, Length(body.Rest(bone))));

    private static float Length(in Matrix4x4 m) => new Vector3(m.M11, m.M12, m.M13).Length();
}
