using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Helpers for override layers that work in character space (the rig root's local frame: +Z forward, +X the character's
/// left, +Y up, metres) on top of the local working bones of a PoseEvaluationEvent: masked pose blends, whole-body
/// rotations about a pivot (rolls, handsprings, leans) applied through the root bone, and forward kinematics of the
/// working pose (where a limb's effector will be, for IK targets).
/// </summary>
public static class RigPoseMath
{
    /// <summary>Bones above the hips: spine, chest, neck, head, shoulders, arms, hands and fingers.</summary>
    public static bool IsUpperBody(string bone) =>
        bone.StartsWith("spine", StringComparison.Ordinal) || bone.StartsWith("chest", StringComparison.Ordinal) ||
        bone.StartsWith("neck", StringComparison.Ordinal) || bone.StartsWith("head", StringComparison.Ordinal) ||
        bone.StartsWith("shoulder", StringComparison.Ordinal) || bone.StartsWith("upper_arm", StringComparison.Ordinal) ||
        bone.StartsWith("forearm", StringComparison.Ordinal) || bone.StartsWith("hand", StringComparison.Ordinal) ||
        IsFinger(bone);

    /// <summary>
    /// Finger bones (f_index.01.L .. f_pinky.03.R, thumb.01.L .., palm.*): the hand shape a pose bakes in (Hand_Fist on
    /// the attack poses). Part of the upper body, so a punch's fist comes with its arm instead of the hand staying open.
    /// </summary>
    public static bool IsFinger(string bone) =>
        bone.StartsWith("f_", StringComparison.Ordinal) || bone.StartsWith("thumb", StringComparison.Ordinal) ||
        bone.StartsWith("palm", StringComparison.Ordinal);

    /// <summary>The legs: thighs, shins, feet, toes.</summary>
    public static bool IsLowerBody(string bone) =>
        bone.StartsWith("thigh", StringComparison.Ordinal) || bone.StartsWith("shin", StringComparison.Ordinal) ||
        bone.StartsWith("foot", StringComparison.Ordinal) || bone.StartsWith("toe", StringComparison.Ordinal);

    /// <summary>
    /// The bones a leg layer (an attack's lower half, a pose graph node's legs) drives: the legs and the hips, so a kick's
    /// hip tilt comes with it. Not <see cref="IsLowerBody"/>, which locomotion uses for the legs alone.
    /// </summary>
    public static bool IsLegsLayer(string bone) => bone == "hips" || IsLowerBody(bone);

    /// <summary>
    /// The bones an upper-body layer drives when no leg layer plays with it (a pose graph node or a step with no legs pose,
    /// an attack with no lower half): the upper body and the hips, so a hip override on a punch (Atk_Cross) comes with it.
    /// When a leg layer plays too, the hips are the leg layer's (<see cref="IsLegsLayer"/>).
    /// </summary>
    public static bool IsUpperBodyAndHips(string bone) => bone == "hips" || IsUpperBody(bone);

    /// <summary>Every bone a full-body layer drives: upper body, hips and legs.</summary>
    public static bool IsFullBody(string bone) => bone == "hips" || IsUpperBody(bone) || IsLowerBody(bone);

    /// <summary>Blends only the bones the mask accepts (null = all).</summary>
    public static void BlendMasked(Dictionary<string, BonePoseSample> working, CompiledPose? pose, float weight, Func<string, bool>? mask)
    {
        if (pose == null || MathF.Abs(weight) < 1e-4f || !float.IsFinite(weight)) return;
        if (mask == null) { PoseMath.BlendPoseIntoWorking(working, pose, weight); return; }
        var names = pose.BoneNames;
        for (int i = 0; i < names.Length; i++)
        {
            if (!mask(names[i]) || !working.TryGetValue(names[i], out var current)) continue;
            float w = weight * pose.Weights[i];
            if (MathF.Abs(w) < 1e-4f) continue;
            working[names[i]] = PoseMath.BlendSample(current, pose.Samples[i], pose.Channels[i], w);
        }
    }

    private static Matrix4x4 Local(in BonePoseSample s) =>
        Matrix4x4.CreateScale(s.Scale) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(s.Rotation)) * Matrix4x4.CreateTranslation(s.Position);

    private static Matrix4x4 Local(in TransformComponent t) =>
        Matrix4x4.CreateScale(t.Scale) * Matrix4x4.CreateFromQuaternion(t.Rotation.LengthSquared() > 1e-12f ? Quaternion.Normalize(t.Rotation) : Quaternion.Identity)
        * Matrix4x4.CreateTranslation((float)t.Position.X, (float)t.Position.Y, (float)t.Position.Z);

    /// <summary>
    /// Character-space matrix of an entity under the rig (row vectors), using the working sample for every bone the working
    /// pose holds and the entity's own local transform for anything else (armature nodes), up to but not including the rig.
    /// </summary>
    public static Matrix4x4 CharMatrix(Entity rig, Entity entity, Dictionary<string, BonePoseSample> working)
    {
        Matrix4x4 m = Matrix4x4.Identity;
        Entity current = entity;
        for (int depth = 0; depth <= SkeletonHierarchy.MaxDepth && SkeletonHierarchy.IsAlive(current) && current != rig; depth++)
        {
            Matrix4x4 local = current.Has<BoneComponent>() && working.TryGetValue(current.Get<BoneComponent>().BoneName, out var s)
                ? Local(s)
                : current.Has<TransformComponent>() ? Local(current.Get<TransformComponent>()) : Matrix4x4.Identity;
            m *= local;
            if (!SkeletonHierarchy.TryGetParent(current, out Entity parent)) break;
            current = parent;
        }
        return m;
    }

    /// <summary>Character-space position of a bone's head in the working pose.</summary>
    public static Vector3 CharPosition(Entity rig, Entity bone, Dictionary<string, BonePoseSample> working) =>
        CharMatrix(rig, bone, working).Translation;

    /// <summary>
    /// Turns one bone by a character-space rotation about its own joint (twisting the spine toward the look, tilting the
    /// neck): the working sample's local rotation is rewritten so the bone's character-space rotation gains
    /// <paramref name="charRotation"/> on top. Everything below it follows.
    /// </summary>
    public static void RotateBoneInCharSpace(Entity rig, Entity bone, Dictionary<string, BonePoseSample> working, Quaternion charRotation)
    {
        if (!SkeletonHierarchy.IsAlive(bone) || !bone.Has<BoneComponent>()) return;
        string name = bone.Get<BoneComponent>().BoneName;
        if (!working.TryGetValue(name, out var sample)) return;
        if (!SkeletonHierarchy.TryGetParent(bone, out Entity parent)) return;
        Matrix4x4 parentChar = parent == rig ? Matrix4x4.Identity : CharMatrix(rig, parent, working);
        if (!Matrix4x4.Decompose(parentChar, out _, out Quaternion parentRot, out _)) return;
        parentRot = Quaternion.Normalize(parentRot);
        Quaternion charRot = Quaternion.Concatenate(Quaternion.Normalize(sample.Rotation), parentRot);
        Quaternion local = Quaternion.Concatenate(Quaternion.Concatenate(charRot, charRotation), Quaternion.Inverse(parentRot));
        if (!float.IsFinite(local.X) || !float.IsFinite(local.W)) return;
        sample.Rotation = Quaternion.Normalize(local);
        working[name] = sample;
    }

    /// <summary>
    /// Rotates the whole body by a character-space rotation about a pivot and then moves it by an offset, by rewriting the
    /// root bone's local sample. Everything below the root follows.
    /// </summary>
    public static void TransformRoot(Entity rig, Entity rootBone, Dictionary<string, BonePoseSample> working, Quaternion rotation, Vector3 pivot, Vector3 offset)
    {
        if (!SkeletonHierarchy.IsAlive(rootBone) || !rootBone.Has<BoneComponent>()) return;
        string name = rootBone.Get<BoneComponent>().BoneName;
        if (!working.TryGetValue(name, out var sample)) return;
        if (!SkeletonHierarchy.TryGetParent(rootBone, out Entity parent)) return;

        Matrix4x4 parentChar = parent == rig ? Matrix4x4.Identity : CharMatrix(rig, parent, working);
        if (!Matrix4x4.Invert(parentChar, out Matrix4x4 charToParent)) return;
        Matrix4x4 rootChar = Local(sample) * parentChar;
        Matrix4x4 move = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(pivot + offset);
        Matrix4x4 newLocal = rootChar * move * charToParent;
        if (!Matrix4x4.Decompose(newLocal, out Vector3 scale, out Quaternion rot, out Vector3 pos)) return;
        sample.Position = pos;
        sample.Rotation = Quaternion.Normalize(rot);
        sample.Scale = scale;
        working[name] = sample;
    }

    /// <summary>World position of a character-space point.</summary>
    public static Silk.NET.Maths.Vector3D<double> ToWorld(Entity rig, Vector3 charPoint)
    {
        var frame = PoseAuthoring.GetRigFrame(rig);
        Vector3 scale = rig.Has<TransformComponent>() ? rig.Get<TransformComponent>().Scale : Vector3.One;
        return frame.ToWorld(charPoint * scale);
    }
}
