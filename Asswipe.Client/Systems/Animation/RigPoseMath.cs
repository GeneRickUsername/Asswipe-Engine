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
        => PoseMath.BlendPoseIntoWorking(working, pose, weight, mask);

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

    /// <summary>
    /// The height the legs stand at, from the two feet's heights: both feet stand when they are within
    /// <paramref name="mergeTolerance"/> of each other (their average), else the lower one stands and the other stays raised.
    /// </summary>
    public static float StandingFootHeight(float left, float right, float mergeTolerance) =>
        MathF.Abs(left - right) <= mergeTolerance ? 0.5f * (left + right) : MathF.Min(left, right);

    [ThreadStatic] private static Dictionary<string, BonePoseSample>? _restScratch;

    /// <summary>
    /// Puts the posed legs on the floor: the root is lowered (or raised) until the standing foot height
    /// (<see cref="StandingFootHeight"/>) is the rest pose's. A pose authored with its feet off the floor under standing
    /// hips (a wide guard stance) sinks into bent knees. Returns the drop (m).
    /// </summary>
    public static float StandOnLegs(Entity rig, Dictionary<string, BonePoseSample> working, IReadOnlyDictionary<string, BonePoseSample> rest,
        Dictionary<string, Entity> bones, float mergeTolerance = 0.1f, float maxDrop = 0.6f)
    {
        if (!rig.Has<SkeletonComponent>() || !bones.TryGetValue("foot.L", out var l) || !bones.TryGetValue("foot.R", out var r)) return 0f;
        Entity root = rig.Get<SkeletonComponent>().RootBone;
        if (!SkeletonHierarchy.IsAlive(root) || !SkeletonHierarchy.IsAlive(l) || !SkeletonHierarchy.IsAlive(r)) return 0f;
        var scratch = _restScratch ??= new Dictionary<string, BonePoseSample>(StringComparer.Ordinal);
        scratch.Clear();
        foreach (var kv in rest) scratch[kv.Key] = kv.Value;
        float restHeight = MathF.Min(CharPosition(rig, l, scratch).Y, CharPosition(rig, r, scratch).Y);
        float drop = StandingFootHeight(CharPosition(rig, l, working).Y, CharPosition(rig, r, working).Y, mergeTolerance) - restHeight;
        if (!float.IsFinite(drop) || MathF.Abs(drop) < 0.0005f) return 0f;
        drop = Math.Clamp(drop, -0.1f, maxDrop);
        TransformRoot(rig, root, working, Quaternion.Identity, Vector3.Zero, new Vector3(0f, -drop, 0f));
        return drop;
    }

    /// <summary>World position of a character-space point.</summary>
    public static Silk.NET.Maths.Vector3D<double> ToWorld(Entity rig, Vector3 charPoint)
    {
        var frame = PoseAuthoring.GetRigFrame(rig);
        Vector3 scale = rig.Has<TransformComponent>() ? rig.Get<TransformComponent>().Scale : Vector3.One;
        return frame.ToWorld(charPoint * scale);
    }

    /// <summary>
    /// Places a two-bone limb (<paramref name="upper"/> -> <paramref name="lower"/> -> <paramref name="end"/>) directly in
    /// character space by aiming the upper link toward <paramref name="targetMid"/> (exact elbow/knee position) and the lower
    /// link toward <paramref name="targetEnd"/> (exact hand/foot position), while aligning upper-bone axial twist to the bend
    /// plane so hinges flex anatomically without twisting inside-out. Independent of bind-pose T-pose/A-pose angles.
    /// </summary>
    public static void AlignTwoBoneInCharSpace(
        Entity rig,
        Entity upper,
        Entity lower,
        Entity end,
        Dictionary<string, BonePoseSample> working,
        Vector3 targetMid,
        Vector3 targetEnd,
        Vector3 poleHint,
        float weight = 1f)
    {
        weight = Math.Clamp(weight, 0f, 1f);
        if (weight <= 1e-4f) return;
        if (!SkeletonHierarchy.IsAlive(upper) || !SkeletonHierarchy.IsAlive(lower) || !SkeletonHierarchy.IsAlive(end)) return;

        Vector3 p0 = CharPosition(rig, upper, working);
        Vector3 p1 = CharPosition(rig, lower, working);
        Vector3 curUpper = p1 - p0;
        Vector3 wantUpper = targetMid - p0;
        if (curUpper.LengthSquared() < 1e-8f || wantUpper.LengthSquared() < 1e-8f) return;

        Vector3 curUpperDir = Vector3.Normalize(curUpper);
        Vector3 wantUpperDir = Vector3.Normalize(wantUpper);

        // 1. Swing upper bone onto desired elbow/knee direction.
        Quaternion qSwing = QuaternionExtensions.CreateFromTwoVectors(curUpperDir, wantUpperDir);
        RotateBoneInCharSpace(rig, upper, working, Quaternion.Slerp(Quaternion.Identity, qSwing, weight));

        // 2. Stabilize upper-bone axial twist so the joint's natural hinge bend plane lines up with wantLowerDir (or -poleHint).
        Vector3 p1After = CharPosition(rig, lower, working);
        Vector3 p2After = CharPosition(rig, end, working);
        Vector3 curLower = p2After - p1After;
        Vector3 wantLower = targetEnd - p1After;
        if (curLower.LengthSquared() < 1e-8f || wantLower.LengthSquared() < 1e-8f) return;

        Vector3 curLowerDir = Vector3.Normalize(curLower);
        Vector3 wantLowerDir = Vector3.Normalize(wantLower);
        Vector3 upperDirNow = Vector3.Normalize(p1After - p0);

        Vector3 curPerp = curLowerDir - upperDirNow * Vector3.Dot(curLowerDir, upperDirNow);
        Vector3 wantPerp = wantLowerDir - upperDirNow * Vector3.Dot(wantLowerDir, upperDirNow);
        if (wantPerp.LengthSquared() < 1e-3f && poleHint.LengthSquared() > 1e-6f)
        {
            Vector3 negPole = -Vector3.Normalize(poleHint);
            wantPerp = negPole - upperDirNow * Vector3.Dot(negPole, upperDirNow);
        }

        if (curPerp.LengthSquared() > 1e-4f && wantPerp.LengthSquared() > 1e-4f)
        {
            curPerp = Vector3.Normalize(curPerp);
            wantPerp = Vector3.Normalize(wantPerp);
            float twist = MathF.Atan2(Vector3.Dot(Vector3.Cross(curPerp, wantPerp), upperDirNow), Math.Clamp(Vector3.Dot(curPerp, wantPerp), -1f, 1f));
            if (float.IsFinite(twist) && MathF.Abs(twist) > 1e-4f)
                RotateBoneInCharSpace(rig, upper, working, Quaternion.CreateFromAxisAngle(upperDirNow, twist * weight));
        }

        // 3. Aim lower bone onto desired wrist/ankle direction.
        p1After = CharPosition(rig, lower, working);
        p2After = CharPosition(rig, end, working);
        curLower = p2After - p1After;
        wantLower = targetEnd - p1After;
        if (curLower.LengthSquared() < 1e-8f || wantLower.LengthSquared() < 1e-8f) return;

        Quaternion qLower = QuaternionExtensions.CreateFromTwoVectors(Vector3.Normalize(curLower), Vector3.Normalize(wantLower));
        RotateBoneInCharSpace(rig, lower, working, Quaternion.Slerp(Quaternion.Identity, qLower, weight));
    }

    /// <summary>
    /// Exact analytical law-of-cosines two-bone IK directly in character space: solves the elbow/knee position for
    /// <paramref name="targetEnd"/> biased toward <paramref name="poleDir"/>, then aligns the limb via
    /// <see cref="AlignTwoBoneInCharSpace"/>.
    /// </summary>
    public static void SolveTwoBoneInCharSpace(
        Entity rig,
        Entity upper,
        Entity lower,
        Entity end,
        Dictionary<string, BonePoseSample> working,
        Vector3 targetEnd,
        Vector3 poleDir,
        float weight = 1f)
    {
        if (!SkeletonHierarchy.IsAlive(upper) || !SkeletonHierarchy.IsAlive(lower) || !SkeletonHierarchy.IsAlive(end)) return;

        Vector3 p0 = CharPosition(rig, upper, working);
        Vector3 p1 = CharPosition(rig, lower, working);
        Vector3 p2 = CharPosition(rig, end, working);
        float l1 = (p1 - p0).Length();
        float l2 = (p2 - p1).Length();
        if (l1 < 1e-4f || l2 < 1e-4f) return;

        Vector3 toEnd = targetEnd - p0;
        float rawDist = toEnd.Length();
        if (rawDist < 1e-5f) return;

        Vector3 axis = toEnd / rawDist;
        float minDist = MathF.Abs(l1 - l2) + 0.015f;
        float maxDist = (l1 + l2) * 0.992f;
        float dist = Math.Clamp(rawDist, minDist, maxDist);

        // Law of cosines: distance along axis and perpendicular height to the mid joint.
        float along = (l1 * l1 + dist * dist - l2 * l2) / (2f * dist);
        float perpSq = MathF.Max(0f, l1 * l1 - along * along);
        float perp = MathF.Sqrt(perpSq);

        Vector3 bend = poleDir - axis * Vector3.Dot(poleDir, axis);
        if (bend.LengthSquared() < 1e-6f)
            bend = Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        bend = Vector3.Normalize(bend);

        Vector3 mid = p0 + axis * along + bend * perp;
        Vector3 clampedEnd = p0 + axis * dist;
        AlignTwoBoneInCharSpace(rig, upper, lower, end, working, mid, clampedEnd, bend, weight);
    }

    /// <summary>
    /// Analytical two-bone arm IK in character space with torso/chest/head capsule avoidance.
    /// Swivels the elbow around the shoulder-&gt;wrist axis (and nudges non-pinned hands outward when needed)
    /// so arms and forearms wrap cleanly around the ribcage during sword guards, swings, and cross-body reaches.
    /// </summary>
    public static void SolveTwoBoneAvoidingTorsoInCharSpace(
        Entity rig,
        Entity upper,
        Entity lower,
        Entity end,
        Dictionary<string, BonePoseSample> working,
        Vector3 targetEnd,
        Vector3 poleDir,
        ReadOnlySpan<Asswipe.Shared.Animation.TorsoCapsule> capsules,
        float weight = 1f,
        bool pinHand = false,
        float armRadius = Asswipe.Shared.Animation.TorsoAvoidance.DefaultArmRadius)
    {
        if (!SkeletonHierarchy.IsAlive(upper) || !SkeletonHierarchy.IsAlive(lower) || !SkeletonHierarchy.IsAlive(end)) return;

        Vector3 p0 = CharPosition(rig, upper, working);
        Vector3 p1 = CharPosition(rig, lower, working);
        Vector3 p2 = CharPosition(rig, end, working);
        float l1 = (p1 - p0).Length();
        float l2 = (p2 - p1).Length();
        if (l1 < 1e-4f || l2 < 1e-4f) return;

        if (!Asswipe.Shared.Animation.TorsoAvoidance.SolveTwoBoneAvoidingTorso(
            p0, l1, l2, targetEnd, poleDir, capsules, armRadius, pinHand,
            out Vector3 mid, out Vector3 clampedEnd, out Vector3 bend))
            return;

        AlignTwoBoneInCharSpace(rig, upper, lower, end, working, mid, clampedEnd, bend, weight);
    }
}
