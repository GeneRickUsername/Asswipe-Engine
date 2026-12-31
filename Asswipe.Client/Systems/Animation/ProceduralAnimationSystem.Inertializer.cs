using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Quintic Pose Inertializer (David Bollo, GDC 2018 — Gears of War 4 / Fox Engine-style zero-latency state interrupts).
/// Whenever a character's discrete locomotion/maneuver/posture state changes (e.g. Sprint -&gt; BrakeSlide, BrakeSlide -&gt; Dive,
/// DolphinDive -&gt; FrontCrawl, ProneToStand -&gt; Roll), captures the exact per-bone position &amp; quaternion rotation delta
/// between the previous frame's final pose and the new target pose, then decays that offset smoothly to zero over
/// <see cref="ProceduralMotionConfigComponent.InertializeDuration"/> (~0.13 s) with a C2 quintic polynomial.
/// Result: 1-frame controller state interrupts with zero visual pop and zero crossfade lag!
/// </summary>
public sealed partial class ProceduralAnimationSystem
{
    private readonly record struct PoseStateKey(
        MovementMode Mode,
        Maneuver Maneuver,
        RollStyle RollStyle,
        PostureTransition PostureTransition,
        LocomotionAction LocoAction,
        VaultKind VaultKind,
        PoleActionKind PoleKind,
        byte WallParkourBucket,
        byte JumpBucket,
        HandstandPhase Handstand);

    private sealed class InertializerState
    {
        public bool HasPrevious;
        public PoseStateKey LastKey;
        public float TimeRemaining;
        public float Duration = 0.13f;

        public readonly Dictionary<string, Vector3> PrevPos = new(StringComparer.Ordinal);
        public readonly Dictionary<string, Quaternion> PrevRot = new(StringComparer.Ordinal);

        public readonly Dictionary<string, Vector3> OffsetPos = new(StringComparer.Ordinal);
        public readonly Dictionary<string, Quaternion> OffsetRot = new(StringComparer.Ordinal);
    }

    private readonly RigMap<InertializerState> _inertializers = new();

    private void ApplyPoseInertializer(Entity rig, in PoseEvaluationEvent ev)
    {
        if (!rig.Has<CombatMovementComponent>()) return;
        ref readonly var mv = ref rig.Get<CombatMovementComponent>();
        // Bucket continuous airborne Ascent/Apex/Descent together so inertialization only fires at Takeoff/Airborne/Landing edges!
        byte jumpBucket = mv.JumpPhase switch
        {
            JumpPhase.Takeoff => 1,
            JumpPhase.Ascent or JumpPhase.Apex or JumpPhase.Descent => 2,
            JumpPhase.Landing => 3,
            _ => 0,
        };
        byte wallBucket = mv.TicTacTimer > 0f ? (byte)3
            : mv.Mode == MovementMode.WallRun ? (mv.WallIsFront ? (byte)2 : (byte)1)
            : (byte)0;
        var key = new PoseStateKey(mv.Mode, mv.Maneuver, mv.RollStyle, mv.PostureTransition, mv.LocoAction, mv.VaultKind, mv.PoleKind, wallBucket, jumpBucket, mv.Handstand);

        if (!_inertializers.TryGetValue(rig, out var st))
            _inertializers[rig] = st = new InertializerState();

        var working = ev.WorkingBones;
        float dt = Math.Clamp(ev.DeltaTime, 0.001f, 0.05f);

        if (!st.HasPrevious)
        {
            SnapshotCurrentPose(st, working, key);
            return;
        }

        // State switch detected! Capture exact per-bone delta (previous final pose -> new target pose) so the transition starts with ZERO pop!
        if (key != st.LastKey)
        {
            float cfgDur = rig.Has<ProceduralMotionConfigComponent>()
                ? rig.Get<ProceduralMotionConfigComponent>().InertializeDuration : 0.13f;
            st.Duration = Math.Clamp(cfgDur > 0.02f ? cfgDur : 0.13f, 0.05f, 0.35f);
            st.TimeRemaining = st.Duration;
            st.LastKey = key;

            st.OffsetPos.Clear();
            st.OffsetRot.Clear();
            foreach (var (name, target) in working)
            {
                if (!st.PrevPos.TryGetValue(name, out var prevP) || !st.PrevRot.TryGetValue(name, out var prevR))
                    continue;
                Vector3 dp = prevP - target.Position;
                // Shortest-arc delta quaternion qDelta such that target.Rotation * qDelta == prevR
                Quaternion targetQ = Quaternion.Normalize(target.Rotation);
                Quaternion prevQ = Quaternion.Normalize(prevR);
                if (Quaternion.Dot(targetQ, prevQ) < 0f) prevQ = -prevQ;
                Quaternion dq = Quaternion.Normalize(Quaternion.Inverse(targetQ) * prevQ);

                if (dp.LengthSquared() > 1e-8f) st.OffsetPos[name] = dp;
                if (MathF.Abs(dq.W) < 0.999995f) st.OffsetRot[name] = dq;
            }
        }

        // Decay any active inertialization delta via C2 quintic polynomial (1 at u=0 -> 0 at u=1 with zero slope & curvature at both ends!)
        if (st.TimeRemaining > 0f)
        {
            st.TimeRemaining = MathF.Max(0f, st.TimeRemaining - dt);
            float u = 1f - (st.TimeRemaining / MathF.Max(1e-4f, st.Duration));
            float smooth = u * u * u * (u * (u * 6f - 15f) + 10f);
            float keep = 1f - smooth;

            if (keep > 1e-4f)
            {
                foreach (var name in st.OffsetPos.Keys)
                {
                    if (!working.TryGetValue(name, out var sample)) continue;
                    sample.Position += st.OffsetPos[name] * keep;
                    working[name] = sample;
                }
                foreach (var name in st.OffsetRot.Keys)
                {
                    if (!working.TryGetValue(name, out var sample)) continue;
                    Quaternion decayed = Quaternion.Slerp(Quaternion.Identity, st.OffsetRot[name], keep);
                    sample.Rotation = Quaternion.Normalize(sample.Rotation * decayed);
                    working[name] = sample;
                }
            }
            else
            {
                st.OffsetPos.Clear();
                st.OffsetRot.Clear();
            }
        }

        // Record final post-inertialized pose as next frame's "previous" (handles chained back-to-back interrupts seamlessly!)
        SnapshotCurrentPose(st, working, key);
    }

    private static void SnapshotCurrentPose(InertializerState st, Dictionary<string, BonePoseSample> working, PoseStateKey key)
    {
        st.HasPrevious = true;
        st.LastKey = key;
        foreach (var (name, sample) in working)
        {
            st.PrevPos[name] = sample.Position;
            st.PrevRot[name] = sample.Rotation;
        }
    }
}
