using System.Numerics;
using Asswipe.Client.Systems.Editor;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>Where the mouse can take a gun's working parts, in the weapon's frame, and how far along its way a part is dragged.</summary>
public static class WeaponPartHandles
{
    /// <summary>Something the mouse can take: where it is now, and how it goes for each metre of its travel. -1 is a bowstring.</summary>
    public readonly record struct Handle(int Part, Vector3 At, Vector3 Move);

    private static readonly Dictionary<(WeaponRigSystem.Model Model, string Bone), Vector3> Middles = new();

    public static void Collect(WeaponRigSystem.Model rig, WeaponMechanism m, IReadOnlyList<float> travelled, List<Handle> into)
    {
        if (travelled.Count != m.Parts.Count) return;
        for (int i = 0; i < m.Parts.Count; i++)
        {
            var part = m.Parts[i];
            if (part.Bone.Length == 0) continue;
            Vector3 middle = Middle(rig, part.Bone), pin = rig.Skeleton.At(part.Bone);
            var pose = WeaponPose.Moved(part, travelled[i]);
            Vector3 axis = part.Axis.LengthSquared() > 1e-8f ? Vector3.Normalize(part.Axis) : Vector3.UnitZ;
            into.Add(part.Motion == MechanismMotion.Slide
                ? new Handle(i, middle + pose.Move, axis)
                : new Handle(i, pin + Vector3.Transform(middle - pin, pose.Turn), Vector3.Cross(axis, Vector3.Transform(middle - pin, pose.Turn)) / MathF.Max(1e-4f, part.Arm)));
        }
    }

    /// <summary>The middle of what a bone moves.</summary>
    private static Vector3 Middle(WeaponRigSystem.Model rig, string bone)
    {
        if (Middles.TryGetValue((rig, bone), out var middle)) return middle;
        middle = rig.Skeleton.At(bone);
        if (rig.Bones.TryGetValue(bone, out uint slot))
        {
            Vector3 low = new(float.MaxValue), high = new(float.MinValue);
            foreach (var v in rig.Vertices)
                if (v.BoneIndices.X == slot && v.BoneWeights.X > 0.5f) (low, high) = (Vector3.Min(low, v.Position), Vector3.Max(high, v.Position));
            if (low.X <= high.X) middle = (low + high) * 0.5f;
        }
        return Middles[(rig, bone)] = middle;
    }

    /// <summary>How far along the handle's way the mouse is: the point of that line nearest to the mouse's ray.</summary>
    public static bool Along(in Handle handle, in Vector3D<double> origin, Quaternion turn, out float x)
    {
        x = 0f;
        float scale = handle.Move.Length();
        if (scale < 1e-6f || !EditorViewport.TryMouseRay(out var eye, out var ray)) return false;
        Vector3 way = Vector3.Transform(handle.Move / scale, turn), to = (origin - eye).ToFloat() + Vector3.Transform(handle.At, turn);
        ray = Vector3.Normalize(ray);
        float b = Vector3.Dot(way, ray), across = 1f - b * b;
        if (across < 1e-3f) return false; // looking straight along it
        x = (b * Vector3.Dot(ray, to) - Vector3.Dot(way, to)) / across / scale;
        return float.IsFinite(x);
    }
}
