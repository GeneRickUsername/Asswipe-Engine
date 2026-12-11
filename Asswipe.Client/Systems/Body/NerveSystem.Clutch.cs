using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Body;

/// <summary>
/// Clutching: the hit spot is stored in the hit bone's frame (so the hand follows the wound through animation and ragdoll),
/// then each clutching arm is bent onto it with a two-bone IK in the Overlay stage, and the chest hunches towards it. The
/// result is part of the animated pose, so an active ragdoll's motors hold the clutch too; in IkOverrides the hand chains'
/// FABRIK targets are moved to where the posed hands are, so the effector IK agrees.
/// </summary>
public sealed partial class NerveSystem
{
    /// <summary>Forward bend to reach a leg wound at the shin (degrees; less the higher the wound).</summary>
    public float LegHunchDegrees { get; set; } = 55f;
    /// <summary>Where a hurt arm tucks its hand, from the chest bone (m): to its own side, down, forward.</summary>
    public float TuckSide { get; set; } = 0.04f;
    public float TuckDrop { get; set; } = 0.22f;
    public float TuckForward { get; set; } = 0.17f;
    /// <summary>Where the last clutch posed the hands (world; tests, debug), before physics and IK.</summary>
    public (Vector3D<double> Left, Vector3D<double> Right) LastPosedHands { get; private set; }
    /// <summary>Forward bend of the last clutch posed (degrees; tests, debug).</summary>
    public float LastHunchDegrees { get; private set; }
    /// <summary>Last tuck posed (tests, debug): the hurt arm's hand bone, where it was sent (world) and the weight.</summary>
    public (string Hand, Vector3D<double> Target, float Weight) LastTuck { get; private set; }

    /// <summary>How far off the surface the wrist rests (the palm covers the wound).</summary>
    public float ClutchStandOff { get; set; } = 0.07f;
    /// <summary>Hunch towards the wound at full clutch, and when collapsed (degrees).</summary>
    public float HunchDegrees { get; set; } = 12f;
    public float CollapseHunchDegrees { get; set; } = 35f;

    /// <summary>Last clutch posed (tests, debug): the hands, the wound in world space, and the clutch weight.</summary>
    public (ClutchHands Hands, Vector3D<double> Wound, float Weight) LastClutch { get; private set; }

    private readonly Dictionary<string, Entity> _clutchBones = new(StringComparer.Ordinal);

    private static readonly string[] ArmL = { "upper_arm.L", "forearm.L", "hand.L" };
    private static readonly string[] ArmR = { "upper_arm.R", "forearm.R", "hand.R" };

    private void StartClutch(Entity rig, string bone, HitZone zone, Vector3D<double> point, Vector3 direction, float damage, float pain, bool pressing = false)
    {
        // Which hands can hold it at all (WoundReach): the other arm for an arm wound, both for the trunk, head or a leg,
        // less an arm too hurt to work. No hand for it: nothing holds it.
        ClutchHands avail = WoundReach.HandsFor(rig, bone);
        if (avail == ClutchHands.None) return;
        SkeletonHierarchy.BuildBoneNameMap(rig, _clutchBones);
        if (!_clutchBones.TryGetValue(bone, out var b)) return;

        ref var n = ref rig.Get<NerveComponent>();
        var world = SkeletonHierarchy.ComputeWorldMatrix(b);
        Quaternion rot = BoneColliderMath.ExtractRotation(world);
        Quaternion inv = Quaternion.Inverse(rot);
        Vector3 local = Vector3.Transform((point - world.GetTranslation()).ToFloat(), inv);
        Vector3 normal = direction.LengthSquared() > 1e-8f ? Vector3.Transform(-Vector3.Normalize(direction), inv) : Vector3.UnitZ;

        // Which hand: an arm wound is held by the other hand (the hurt arm tucks in, see PoseClutch); a leg wound with
        // both (bending over to it); the trunk or head with both when pressing it, a big hit or massive pain, else with
        // the hand on the wound's side. Only hands that work.
        ClutchHands hands;
        var region = WoundReach.RegionOf(bone);
        if (region != WoundRegion.Trunk || pressing || damage >= n.TwoHandDamage || n.Pain >= n.MassivePain) hands = avail;
        else
        {
            hands = SideOf(rig, point) ? ClutchHands.Left : ClutchHands.Right;
            if ((hands & avail) == 0) hands = avail;
            hands &= avail;
        }

        // A stronger, newer wound takes over; a lighter one while already clutching only extends the hold.
        float hold = Math.Clamp(1.5f + pain / 15f, 1.5f, 6f);
        if (n.ClutchWeight > 0.2f && n.ClutchHold > hold * 0.5f && pain < 10f) { n.ClutchHold = MathF.Max(n.ClutchHold, hold); return; }
        // Already holding a wound: the hands slide over to the new one instead of jumping there in one frame.
        if (n.Clutch != ClutchHands.None && n.ClutchWeight > 0.02f && !string.IsNullOrEmpty(n.ClutchBone))
        {
            n.PrevClutch = n.Clutch;
            n.PrevClutchBone = n.ClutchBone;
            n.PrevClutchPoint = n.ClutchPoint;
            n.PrevClutchNormal = n.ClutchNormal;
            n.ClutchBlend = 0f;
        }
        else { n.PrevClutch = ClutchHands.None; n.ClutchBlend = 1f; }
        n.Clutch = hands;
        n.ClutchBone = bone;
        n.ClutchPoint = local;
        n.ClutchNormal = normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : Vector3.UnitZ;
        n.ClutchHold = MathF.Max(n.ClutchHold, hold);
    }

    /// <summary>Which bleed each pressing character's hands are on (so a held press does not restart every frame).</summary>
    private readonly Dictionary<Entity, int> _pressClutch = new();

    /// <summary>
    /// A chosen press (CirculationSystem.PressWound, asked for this frame before the nerves run) puts the hand on the
    /// wound it presses, pain or not: the wound being held is the one the clutch shows.
    /// </summary>
    private void PressClutch(Entity rig, ref NerveComponent n, bool dead)
    {
        n.ClutchPressing = false;
        if (dead || !rig.Has<CirculationComponent>()) { _pressClutch.Remove(rig); return; }
        var c = rig.Get<CirculationComponent>();
        if (c.PressWanted <= 0f) { _pressClutch.Remove(rig); return; }
        Bleed? bleed = null;
        if (c.Bleeds != null && c.PressedBleedId >= 0)
            foreach (var b in c.Bleeds) if (b.Id == c.PressedBleedId) { bleed = b; break; }
        bleed ??= CirculationSystem.WorstPressable(rig, c);
        if (bleed == null || string.IsNullOrEmpty(bleed.Bone)) return;

        n.ClutchPressing = true;
        n.ClutchHold = MathF.Max(n.ClutchHold, 0.25f);
        if (n.Clutch == WoundReach.HandsFor(rig, bleed.Bone) && n.ClutchBone == bleed.Bone && _pressClutch.TryGetValue(rig, out int on) && on == bleed.Id) return;

        // Where the wound is now: it moved with its bone since the hit.
        SkeletonHierarchy.BuildBoneNameMap(rig, _clutchBones);
        if (!_clutchBones.TryGetValue(bleed.Bone, out var bone)) return;
        Vector3D<double> point = bleed.Point;
        Vector3 outward = -bleed.Direction;
        if (bleed.HasLocal)
        {
            var world = SkeletonHierarchy.ComputeWorldMatrix(bone);
            point = Vector3D.Transform(new Vector3D<double>(bleed.Local.X, bleed.Local.Y, bleed.Local.Z), world);
            outward = Vector3D.TransformNormal(new Vector3D<double>(bleed.LocalOut.X, bleed.LocalOut.Y, bleed.LocalOut.Z), world).ToFloat();
        }
        // Painful enough to take the hands over from an older clutch; the hands are the ones the wound's place wants.
        StartClutch(rig, bleed.Bone, HitZone.Chest, point, -outward, 0f, 10f, pressing: true);
        ref var nerve = ref rig.Get<NerveComponent>();
        nerve.ClutchPressing = true;
        _pressClutch[rig] = bleed.Id;
    }

    /// <summary>True when the world point is on the character's left (closer to hand.L's side of the body).</summary>
    private bool SideOf(Entity rig, Vector3D<double> point)
    {
        if (!_clutchBones.TryGetValue("upper_arm.L", out var l) || !_clutchBones.TryGetValue("upper_arm.R", out var r)) return false;
        var pl = SkeletonHierarchy.ComputeWorldMatrix(l).GetTranslation();
        var pr = SkeletonHierarchy.ComputeWorldMatrix(r).GetTranslation();
        Vector3 across = (pl - pr).ToFloat();
        Vector3 mid = ((pl + pr) * 0.5).ToFloat();
        return Vector3.Dot(point.ToFloat() - mid, across) > 0f;
    }

    private static void StepClutch(Entity rig, ref NerveComponent n, float dt, bool dead)
    {
        if (dead) { n.ClutchHold = 0f; }
        // Collapsed: every hand that can hold the wound does (never the hurt arm on itself).
        if (n.Collapsed && n.Clutch != ClutchHands.None) { n.Clutch = WoundReach.HandsFor(rig, n.ClutchBone); n.ClutchHold = MathF.Max(n.ClutchHold, 0.5f); }
        // An arm that stops working lets go.
        if (n.Clutch != ClutchHands.None && !string.IsNullOrEmpty(n.ClutchBone)) n.Clutch &= WoundReach.HandsFor(rig, n.ClutchBone);
        n.ClutchHold = MathF.Max(0f, n.ClutchHold - dt);
        bool holding = n.Clutch != ClutchHands.None && n.ClutchHold > 0f && (n.Pain >= n.ClutchPain * 0.5f || n.Collapsed || n.ClutchPressing);
        float target = holding ? 1f : 0f;
        float rate = holding ? 5f : 1.6f;
        n.ClutchWeight += Math.Clamp(target - n.ClutchWeight, -rate * dt, rate * dt);
        if (n.ClutchWeight <= 0f && !holding) n.Clutch = ClutchHands.None;
        n.ClutchBlend = MathF.Min(1f, n.ClutchBlend + dt / ClutchMoveSeconds);
        if (n.ClutchBlend >= 1f) n.PrevClutch = ClutchHands.None;
    }

    /// <summary>Seconds the hands take to move from one clutched wound to a newer one.</summary>
    public const float ClutchMoveSeconds = 0.3f;

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage is not (PoseEvaluationStage.Overlay or PoseEvaluationStage.IkOverrides)) return;
        Entity rig = ev.RootEntity;
        if (!rig.Has<NerveComponent>()) return;
        var n = rig.Get<NerveComponent>();
        if (n.Clutch == ClutchHands.None || n.ClutchWeight <= 0.001f) return;

        SkeletonHierarchy.BuildBoneNameMap(rig, _clutchBones);
        if (!_clutchBones.TryGetValue(n.ClutchBone, out var woundBone)) return;

        if (ev.Stage == PoseEvaluationStage.Overlay) PoseClutch(rig, n, woundBone, ev);
        else PlaceClutchTargets(rig, n, ev);
    }

    private void PoseClutch(Entity rig, in NerveComponent n, Entity woundBone, in PoseEvaluationEvent ev)
    {
        var working = ev.WorkingBones;
        float w = SmoothStep(0f, 1f, n.ClutchWeight);
        var region = WoundReach.RegionOf(n.ClutchBone);

        // Hunch towards the wound first (the arms then reach from the hunched chest).
        if (_clutchBones.TryGetValue("chest", out var chest) && _clutchBones.TryGetValue("hips", out var hips))
        {
            Vector3 wound = WoundChar(rig, n, woundBone, working, 0f);
            if (n.PrevClutch != ClutchHands.None && n.ClutchBlend < 1f && _clutchBones.TryGetValue(n.PrevClutchBone, out var pb))
                wound = Vector3.Lerp(WoundChar(rig, n with { ClutchPoint = n.PrevClutchPoint, ClutchNormal = n.PrevClutchNormal }, pb, working, 0f),
                    wound, SmoothStep(0f, 1f, n.ClutchBlend));
            Vector3 hip = RigPoseMath.CharPosition(rig, hips, working);
            Vector3 chestPos = RigPoseMath.CharPosition(rig, chest, working);
            Vector3 up = chestPos - hip;
            Vector3 toward = wound - hip;
            // A leg wound is below the hips: bending "toward" it would tip the body sideways. Bend forward instead
            // (character +Z), leaning a little to the wound's side.
            if (region == WoundRegion.Leg) toward = new Vector3(Math.Clamp(wound.X - hip.X, -0.15f, 0.15f), 0f, 1f);
            Vector3 axis = Vector3.Cross(up, toward);
            if (axis.LengthSquared() > 1e-6f)
            {
                float degrees = (n.Collapsed ? CollapseHunchDegrees : HunchDegrees) * w;
                // A leg wound: bend over to it, further the lower it is (the chest down toward a shin).
                if (region == WoundRegion.Leg && !n.Collapsed)
                    degrees = LegHunchDegrees * w * Math.Clamp((chestPos.Y - wound.Y) / 0.9f, 0.35f, 1f);
                var bend = Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), degrees * MathF.PI / 180f * 0.5f);
                LastHunchDegrees = degrees;
                if (_clutchBones.TryGetValue("spine", out var spine)) RigPoseMath.RotateBoneInCharSpace(rig, spine, working, bend);
                RigPoseMath.RotateBoneInCharSpace(rig, chest, working, bend);
            }
        }

        // An arm wound: the hurt arm tucks in against the body, forearm across the belly, before the other hand goes to it.
        if (region == WoundRegion.Arm && _clutchBones.TryGetValue("chest", out var chestBone))
        {
            bool hurtLeft = n.ClutchBone.EndsWith(".L", StringComparison.Ordinal);
            Vector3 c = RigPoseMath.CharPosition(rig, chestBone, working);
            // Character space: +X the character's left, +Y up, +Z forward.
            Vector3 tuck = c + new Vector3((hurtLeft ? 1f : -1f) * TuckSide, -TuckDrop, TuckForward);
            ReachArm(rig, hurtLeft ? ArmL : ArmR, working, tuck, w, 0f);
            LastTuck = (hurtLeft ? "hand.L" : "hand.R", RigPoseMath.ToWorld(rig, tuck), w);
        }

        Vector3 target = WoundChar(rig, n, woundBone, working, ClutchStandOff);
        // Moving from an older wound: ease the target across, and fade the hands that change over.
        float b = SmoothStep(0f, 1f, n.ClutchBlend);
        ClutchHands prev = n.PrevClutch;
        if (prev != ClutchHands.None && b < 1f && _clutchBones.TryGetValue(n.PrevClutchBone, out var prevBone))
        {
            var old = n with { ClutchPoint = n.PrevClutchPoint, ClutchNormal = n.PrevClutchNormal };
            Vector3 from = WoundChar(rig, old, prevBone, working, ClutchStandOff);
            Vector3 mid = Vector3.Lerp(from, target, b);
            for (int side = 0; side < 2; side++)
            {
                ClutchHands hand = side == 0 ? ClutchHands.Left : ClutchHands.Right;
                bool now = (n.Clutch & hand) != 0, before = (prev & hand) != 0;
                if (!now && !before) continue;
                Vector3 goal = now && before ? mid : now ? target : from;
                float weight = now && before ? w : now ? w * b : w * (1f - b);
                ReachArm(rig, side == 0 ? ArmL : ArmR, working, goal, weight, side == 0 ? 1f : -1f);
            }
            LastClutch = (n.Clutch, RigPoseMath.ToWorld(rig, mid), n.ClutchWeight);
            return;
        }
        if ((n.Clutch & ClutchHands.Left) != 0) ReachArm(rig, ArmL, working, target, w, side: 1f);
        if ((n.Clutch & ClutchHands.Right) != 0) ReachArm(rig, ArmR, working, target, w, side: -1f);
        LastClutch = (n.Clutch, RigPoseMath.ToWorld(rig, target), n.ClutchWeight);
        if (_clutchBones.TryGetValue("hand.L", out var hl) && _clutchBones.TryGetValue("hand.R", out var hr))
            LastPosedHands = (RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, hl, working)), RigPoseMath.ToWorld(rig, RigPoseMath.CharPosition(rig, hr, working)));
    }

    /// <summary>The wound in character space, pushed <paramref name="standOff"/> out along its normal.</summary>
    private static Vector3 WoundChar(Entity rig, in NerveComponent n, Entity woundBone, Dictionary<string, BonePoseSample> working, float standOff)
    {
        Matrix4x4 m = RigPoseMath.CharMatrix(rig, woundBone, working);
        Matrix4x4.Decompose(m, out _, out Quaternion r, out Vector3 t);
        r = Quaternion.Normalize(r);
        return t + Vector3.Transform(n.ClutchPoint + n.ClutchNormal * standOff, r);
    }

    /// <summary>
    /// Two-bone IK in character space: bends upper arm and forearm so the wrist reaches towards <paramref name="target"/>
    /// (blended by <paramref name="weight"/>), keeping the elbow on its current side. Both hands on one wound sit a little
    /// apart (<paramref name="side"/> = +1 left, -1 right).
    /// </summary>
    private void ReachArm(Entity rig, string[] names, Dictionary<string, BonePoseSample> working, Vector3 target, float weight, float side)
    {
        if (!_clutchBones.TryGetValue(names[0], out var upper) || !_clutchBones.TryGetValue(names[1], out var fore) ||
            !_clutchBones.TryGetValue(names[2], out var hand)) return;

        Vector3 s = RigPoseMath.CharPosition(rig, upper, working);
        Vector3 e = RigPoseMath.CharPosition(rig, fore, working);
        Vector3 h = RigPoseMath.CharPosition(rig, hand, working);
        float a = Vector3.Distance(s, e), b = Vector3.Distance(e, h);
        if (a < 1e-3f || b < 1e-3f) return;

        // Offset both-hand clutches sideways so the hands lie next to each other.
        Vector3 across = Vector3.Normalize(s - target);
        Vector3 goal = Vector3.Lerp(h, target + across * 0.035f * MathF.Abs(side), weight);

        Vector3 toGoal = goal - s;
        float d = Math.Clamp(toGoal.Length(), MathF.Abs(a - b) + 1e-3f, a + b - 1e-3f);
        Vector3 u = toGoal.LengthSquared() > 1e-8f ? Vector3.Normalize(toGoal) : Vector3.Normalize(h - s);

        // Elbow plane: keep the current bend direction; straight arms bend down and out.
        Vector3 bendDir = (e - s) - u * Vector3.Dot(e - s, u);
        if (bendDir.LengthSquared() < 1e-6f) bendDir = new Vector3(0f, -1f, 0f) - u * Vector3.Dot(new Vector3(0f, -1f, 0f), u);
        if (bendDir.LengthSquared() < 1e-6f) return;
        Vector3 v = Vector3.Normalize(bendDir);

        float cosA = Math.Clamp((a * a + d * d - b * b) / (2f * a * d), -1f, 1f);
        float sinA = MathF.Sqrt(MathF.Max(0f, 1f - cosA * cosA));
        Vector3 elbow = s + a * (u * cosA + v * sinA);

        RigPoseMath.RotateBoneInCharSpace(rig, upper, working, FromTo(e - s, elbow - s));
        e = RigPoseMath.CharPosition(rig, fore, working);
        h = RigPoseMath.CharPosition(rig, hand, working);
        RigPoseMath.RotateBoneInCharSpace(rig, fore, working, FromTo(h - e, s + u * d - e));
    }

    private static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        if (from.LengthSquared() < 1e-10f || to.LengthSquared() < 1e-10f) return Quaternion.Identity;
        from = Vector3.Normalize(from); to = Vector3.Normalize(to);
        float dot = Vector3.Dot(from, to);
        if (dot > 0.99999f) return Quaternion.Identity;
        if (dot < -0.99999f)
        {
            Vector3 ortho = MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(from, ortho)), MathF.PI);
        }
        Vector3 axis = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(axis, 1f + dot));
    }

    private void PlaceClutchTargets(Entity rig, in NerveComponent n, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<FabrikChainSourceComponent>()) return;
        var chains = rig.Get<FabrikChainSourceComponent>().Chains;
        if (chains == null) return;
        for (int i = 0; i < chains.Count; i++)
        {
            string name = chains[i].EndEffectorBone;
            bool left = name == "hand.L" && (n.Clutch & ClutchHands.Left) != 0;
            bool right = name == "hand.R" && (n.Clutch & ClutchHands.Right) != 0;
            if (!left && !right) continue;
            if (!_clutchBones.TryGetValue(name, out var hand) || !SkeletonHierarchy.IsAlive(hand)) continue;
            Vector3 local = RigPoseMath.CharPosition(rig, hand, ev.WorkingBones);
            if (!float.IsFinite(local.X) || !float.IsFinite(local.Y) || !float.IsFinite(local.Z)) continue;
            var spec = chains[i];
            spec.TargetPosition = RigPoseMath.ToWorld(rig, local); spec.Claimed = true;
            spec.HasTargetRotation = false;
            chains[i] = spec;
        }
    }
}
