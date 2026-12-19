using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The flinch: a damped spring rotation on the struck bone and its parents, added in the OverlayAdditive stage of the pose
/// pipeline. No physics bodies; a few quaternion multiplies per frame per flinching rig. HitReactionSystem decides a blow is
/// a flinch and calls <see cref="Start"/>; the spring is tuned by the rig's <see cref="FlinchConfigComponent"/>, and how far
/// it may swing by the reaction's own FlinchStrength and MaxFlinchDegrees. Runs just after HitReactionSystem.
/// </summary>
public sealed class FlinchSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -54;

    private struct FlinchBone
    {
        public Vector3 Angle;    // raw spring state (radians, bone-local axis-angle)
        public Vector3 Velocity;
        public Vector3 Push;     // angular velocity still to be fed in
    }

    private sealed class Flinch
    {
        public readonly Dictionary<string, FlinchBone> Bones = new(StringComparer.Ordinal);
        public float MaxRadians;
    }

    private readonly Dictionary<Entity, Flinch> _flinches = new();
    private readonly List<Entity> _scratch = new();
    private readonly Dictionary<(Entity, string), float> _flinchPeaks = new();

    /// <summary>Rigs with an active flinch spring.</summary>
    public int FlinchingRigs => _flinches.Count;

    /// <summary>The rig's flinch tuning (the documented fallbacks when it has no FlinchConfig).</summary>
    public static FlinchConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<FlinchConfigComponent>() ? e.Get<FlinchConfigComponent>() : new FlinchConfigComponent();

    /// <summary>Soft limit: the shown rotation approaches <paramref name="max"/> smoothly instead of being clipped to it.</summary>
    private static Vector3 SoftLimit(Vector3 angle, float max)
    {
        float len = angle.Length();
        if (len < 1e-6f || max <= 0f) return angle;
        return angle * (max * MathF.Tanh(len / max) / len);
    }

    /// <summary>Drops a rig's spring (it died, or went to ragdoll).</summary>
    public void Clear(Entity target) => _flinches.Remove(target);

    public void Start(Entity target, in CharacterHitEvent hit, in HitReactionComponent reaction)
    {
        if (reaction.FlinchStrength <= 0f || hit.Impulse <= 0f) return;

        var lookup = new Dictionary<string, Entity>(StringComparer.Ordinal);
        SkeletonHierarchy.BuildBoneNameMap(target, lookup);
        if (!lookup.TryGetValue(hit.Bone, out var bone)) return;

        var cfg = Config(target);
        if (!_flinches.TryGetValue(target, out var flinch))
            _flinches[target] = flinch = new Flinch();
        flinch.MaxRadians = reaction.MaxFlinchDegrees * MathF.PI / 180f;

        Vector3 dir = hit.Direction.LengthSquared() > 1e-10f ? Vector3.Normalize(hit.Direction) : Vector3.UnitZ;
        float falloff = 1f;
        Entity current = bone;
        for (int depth = 0; depth < cfg.ChainDepth && SkeletonHierarchy.IsAlive(current) && current.Has<BoneComponent>(); depth++)
        {
            var world = SkeletonHierarchy.ComputeWorldMatrix(current);
            var boneRot = BoneColliderMath.ExtractRotation(world);
            Vector3 lever = PerpendicularLever((hit.Point - world.GetTranslation()).ToFloat(), dir, boneRot);
            // Torque direction (world) from the impulse acting at the hit point.
            Vector3 axis = Vector3.Cross(lever, dir);
            Vector3 angularVelocityWorld = axis * (hit.Impulse * cfg.Gain * reaction.FlinchStrength * falloff);
            Vector3 local = Vector3.Transform(angularVelocityWorld, Quaternion.Inverse(boneRot));

            string name = current.Get<BoneComponent>().BoneName ?? string.Empty;
            flinch.Bones.TryGetValue(name, out var state);
            state.Push += local; // fed in over RampTime by Update
            flinch.Bones[name] = state;

            falloff *= cfg.ParentFalloff;
            if (!SkeletonHierarchy.TryGetParent(current, out current)) break;
        }
    }

    public override void Update(float dt)
    {
        if (dt <= 0f || _flinches.Count == 0) return;

        _scratch.Clear();
        foreach (var (rig, flinch) in _flinches)
        {
            if (!SkeletonHierarchy.IsAlive(rig)) { _scratch.Add(rig); continue; }

            var cfg = Config(rig);
            float omega = MathF.Tau * cfg.Frequency;
            float k = omega * omega, c = 2f * cfg.Damping * omega;

            bool active = false;
            foreach (var name in flinch.Bones.Keys.ToList())
            {
                var st = flinch.Bones[name];
                // Semi-implicit Euler, substepped so stiff springs stay stable at low frame rates. The pending push is an
                // angular acceleration over the ramp, not a velocity step.
                int steps = Math.Max(1, (int)MathF.Ceiling(dt / cfg.MaxSubstep));
                float h = dt / steps;
                float ramp = MathF.Max(0.005f, cfg.RampTime);
                for (int i = 0; i < steps; i++)
                {
                    Vector3 feed = st.Push * MathF.Min(1f, h / ramp);
                    st.Push -= feed;
                    st.Velocity += feed + (-k * st.Angle - c * st.Velocity) * h;
                    st.Angle += st.Velocity * h;
                }
                if (st.Push.LengthSquared() < 1e-8f) st.Push = Vector3.Zero;
                // Guard only against runaway values; the visible limit is the soft one applied when posing.
                float len = st.Angle.Length(), hard = flinch.MaxRadians * cfg.HardLimitFactor;
                if (len > hard) { st.Angle *= hard / len; st.Velocity *= 0.5f; }
                flinch.Bones[name] = st;
                float shown = SoftLimit(st.Angle, flinch.MaxRadians).Length();
                if (_flinchPeaks.Count < cfg.MaxPeakRecords || _flinchPeaks.ContainsKey((rig, name)))
                    _flinchPeaks[(rig, name)] = MathF.Max(_flinchPeaks.GetValueOrDefault((rig, name)), shown);
                if (st.Angle.LengthSquared() > 1e-6f || st.Velocity.LengthSquared() > 1e-4f || st.Push.LengthSquared() > 1e-6f) active = true;
            }
            if (!active) _scratch.Add(rig);
        }
        foreach (var rig in _scratch) _flinches.Remove(rig);
    }

    [Event]
    public void OnPoseEvaluation(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.OverlayAdditive || !_flinches.TryGetValue(ev.RootEntity, out var flinch)) return;
        // Fully ragdolled the flinch has no business in the motors' target (the hit already moved the bodies).
        if (ev.RootEntity.Has<RagdollComponent>() && ev.RootEntity.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp) return;

        foreach (var (bone, state) in flinch.Bones)
        {
            if (!ev.WorkingBones.TryGetValue(bone, out var sample)) continue;
            Vector3 shown = SoftLimit(state.Angle, flinch.MaxRadians);
            float angle = shown.Length();
            if (angle < 1e-5f) continue;
            var perturb = Quaternion.CreateFromAxisAngle(shown / angle, angle);
            // Rotate in the bone's own frame, after its animated local rotation.
            sample.Rotation = Quaternion.Normalize(Quaternion.Concatenate(perturb, sample.Rotation));
            ev.WorkingBones[bone] = sample;
        }
    }

    /// <summary>Current flinch rotation of a bone in radians (tests / debug).</summary>
    public float FlinchAngle(Entity rig, string bone) =>
        _flinches.TryGetValue(rig, out var f) && f.Bones.TryGetValue(bone, out var s) ? SoftLimit(s.Angle, f.MaxRadians).Length() : 0f;

    /// <summary>Largest flinch rotation (radians) a bone has reached since the last <see cref="ClearFlinchPeaks"/> (tests / debug).</summary>
    public float FlinchPeak(Entity rig, string bone) => _flinchPeaks.GetValueOrDefault((rig, bone));

    public void ClearFlinchPeaks() => _flinchPeaks.Clear();

    /// <summary>
    /// Unit lever arm perpendicular to <paramref name="dir"/>. A hit at the pivot, or one pushing straight along the bone,
    /// has no usable lever; fall back to the bone's own axes so the hit still rocks the bone instead of doing nothing.
    /// </summary>
    private static Vector3 PerpendicularLever(Vector3 lever, Vector3 dir, Quaternion boneRot)
    {
        Span<Vector3> candidates = stackalloc Vector3[]
        {
            lever,
            Vector3.Transform(Vector3.UnitY, boneRot),
            Vector3.Transform(Vector3.UnitX, boneRot),
            Vector3.Transform(Vector3.UnitZ, boneRot),
        };
        foreach (var c in candidates)
        {
            Vector3 perp = c - Vector3.Dot(c, dir) * dir;
            if (c.LengthSquared() > 1e-4f && perp.LengthSquared() > 0.01f * c.LengthSquared()) return Vector3.Normalize(perp);
        }
        return Vector3.UnitY;
    }
}
