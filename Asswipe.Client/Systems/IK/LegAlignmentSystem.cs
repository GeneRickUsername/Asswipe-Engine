using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Systems.IK;
using Asswipe.Shared.Components.Animation;

namespace Asswipe.Client.Systems.IK;

/// <summary>
/// Anatomical foot constraint, after the leg IK (FABRIK at PostPhysics 0) and before the secondary motion:
/// <list type="bullet">
/// <item><b>Foot roll</b>: the foot may roll (tip onto its inner or outer edge) only <see cref="MaxFootRoll"/> degrees
/// against the shin, measured from the rest pose; more is turned back about the foot's own length, so the toe stays put.</item>
/// <item><b>Foot in line with the knee</b>: the knee points the way the foot does. The whole leg turns about the line from
/// the hip to the ankle until the knee is over the foot, and the foot keeps its world orientation, so turning a foot out
/// turns the knee out with it. Hip and ankle do not move, so the IK's foot placement is untouched.</item>
/// </list>
/// Skipped while the ragdoll drives the body.
/// </summary>
public sealed class LegAlignmentSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 2;

    [Dependency] private AnimationEvaluationSystem _evaluation = default!;

    /// <summary>How far (degrees) the foot may roll against the shin, either way.</summary>
    public float MaxFootRoll { get; set; } = 12f;
    /// <summary>Share of the knee-over-foot turn applied (1 = the knee always lines up with the foot).</summary>
    public float KneeFollow { get; set; } = 1f;
    /// <summary>Below this bend (m of the knee off the hip-ankle line) the leg is straight and has no knee direction.</summary>
    public float StraightLeg { get; set; } = 0.025f;
    /// <summary>Fastest the knee turn may change (degrees per second).</summary>
    public float MaxKneeSpeed { get; set; } = 600f;

    private readonly RigMap<(Entity, string), float> _applied = new(k => k.Item1);
    private float _dt;

    private static float Smooth01(float x) { x = Math.Clamp(x, 0f, 1f); return x * x * (3f - 2f * x); }

    private readonly QueryDescription _query = new QueryDescription().WithAll<SkeletonComponent, CombatMovementComponent, TransformComponent>();
    private readonly List<Entity> _rigs = new();
    private readonly Dictionary<string, Entity> _names = new(StringComparer.Ordinal);

    /// <summary>Last frame's knee-to-foot misalignment before the fix and the foot roll after it, degrees (tests, debug).</summary>
    public readonly RigMap<(Entity Rig, string Side), (float KneeOff, float Roll)> Last = new(k => k.Rig);

    public override void Update(float deltaTime)
    {
        _dt = deltaTime;
        _rigs.Clear();
        Core.World.Query(in _query, (Entity rig) => _rigs.Add(rig));
        foreach (var rig in _rigs)
        {
            if (!SkeletonHierarchy.IsAlive(rig) || rig.Has<CreatureRigComponent>()) continue;
            if (_evaluation.Deferred(rig)) continue;
            if (rig.Has<RagdollComponent>() && rig.Get<RagdollComponent>().Mode != RagdollMode.Animated) continue;
            var rest = _evaluation.GetRestPose(rig);
            if (rest == null) continue;
            var names = SkeletonHierarchy.BoneMap(rig);
            foreach (var side in Sides) Align(rig, side, rest, names);
        }
    }

    private static readonly string[] Sides = { "L", "R" };

    private void Align(Entity rig, string side, IReadOnlyDictionary<string, BonePoseSample> rest, Dictionary<string, Entity> names)
    {
        // Out of a ragdoll the legs are the lying pose's (the recovery snapshot): the constraint grows in as it fades.
        float weight = 1f;
        if (rig.Has<AnimationFightComponent>())
        {
            var fight = rig.Get<AnimationFightComponent>();
            if (fight.TemporaryRecoveryPose != null) { float w = Math.Clamp(fight.Weight, 0f, 1f); weight = 1f - w * w * (3f - 2f * w); }
        }
        // Yield during active combat strikes/kicks so LegAlignment never twists a kicking leg off its authored arc.
        if (rig.Has<Asswipe.Shared.Components.Combat.CombatActionComponent>() &&
            rig.Get<Asswipe.Shared.Components.Combat.CombatActionComponent>().State is
                Asswipe.Shared.Components.Combat.CombatActionState.Windup or
                Asswipe.Shared.Components.Combat.CombatActionState.Active or
                Asswipe.Shared.Components.Combat.CombatActionState.Recovery)
            return;

        if (!names.TryGetValue("thigh." + side, out var thigh) || !names.TryGetValue("shin." + side, out var shin)
            || !names.TryGetValue("foot." + side, out var foot) || !names.TryGetValue("toe." + side, out var toe)) return;
        if (!rest.TryGetValue("foot." + side, out var footRest)) return;

        // ---- foot roll, in the shin's frame: the twist about the foot's length beyond the rest pose's, clamped
        ref var footT = ref foot.Get<TransformComponent>();
        Quaternion local = Quaternion.Normalize(footT.Rotation);
        Quaternion restLocal = Quaternion.Normalize(footRest.Rotation);
        Vector3 restFwd = Vector3.Transform(Vector3.UnitY, restLocal);
        Vector3 fwd = Vector3.Transform(Vector3.UnitY, local);
        Quaternion swing = FromTo(restFwd, fwd);
        Quaternion twist = Quaternion.Normalize(local * Quaternion.Inverse(restLocal) * Quaternion.Inverse(swing));
        float roll = SignedAngle(twist, fwd);
        float maxRoll = MaxFootRoll * MathF.PI / 180f;
        if (MathF.Abs(roll) > maxRoll && float.IsFinite(roll) && weight > 0f)
        {
            float limited = MathF.Sign(roll) * maxRoll;
            limited = roll + (limited - roll) * weight;
            var clamped = Quaternion.CreateFromAxisAngle(Vector3.Normalize(fwd), limited);
            footT.Rotation = Quaternion.Normalize(clamped * swing * restLocal);
            roll = limited;
        }

        // ---- knee over the foot: turn the leg about the hip-ankle line
        // Measured from the hip.
        var from = SkeletonHierarchy.ComputeWorldMatrix(thigh).GetTranslation();
        Vector3 P(Entity bone) => (SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation() - from).ToFloat();
        Vector3 hip = Vector3.Zero, knee = P(shin), ankle = P(foot), toeP = P(toe);
        Vector3 axis = ankle - hip;
        float kneeOff = 0f;
        if (axis.LengthSquared() > 1e-4f)
        {
            axis = Vector3.Normalize(axis);
            Vector3 kd = knee - hip; kd -= axis * Vector3.Dot(kd, axis);
            float footLen = Vector3.Distance(toeP, ankle);
            Vector3 fd = toeP - ankle; fd -= axis * Vector3.Dot(fd, axis);
            // The foot must have a direction across the leg (not pointing along it) to line the knee up with.
            float kdLen = kd.Length(), fdLen = fd.Length();
            float turn = 0f;
            if (kdLen > StraightLeg && fdLen > 0.3f * footLen)
            {
                // Both directions fade in from where they stop being defined (a leg just bending, a foot just turning
                // across it), so the turn grows from nothing instead of snapping on at the threshold.
                float defined = Smooth01((kdLen - StraightLeg) / (0.5f * StraightLeg)) * Smooth01((fdLen / MathF.Max(1e-4f, footLen) - 0.3f) / 0.08f);
                kd = Vector3.Normalize(kd); fd = Vector3.Normalize(fd);
                float angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(kd, fd), axis), Vector3.Dot(kd, fd));
                // The knee's plane only has to contain the foot: a foot pointed back past the knee (kneeling, toes
                // behind) is in line too, so fold the turn into +-90 degrees instead of swinging the knee round.
                if (angle > MathF.PI / 2f) angle -= MathF.PI;
                else if (angle < -MathF.PI / 2f) angle += MathF.PI;
                kneeOff = angle * 180f / MathF.PI;
                // Clamp knee-over-foot twist to a sane anatomical cone (+/-32 deg) so twisted combat/strafe feet never
                // override the knee pole vector and spin knees sideways/outwards.
                float clampedAngle = Math.Clamp(angle, -0.56f, 0.56f);
                // Near 90 degrees the fold flips sides, so the turn eases out between 60 and 90 (continuous through it).
                float edge = Math.Clamp((90f - MathF.Abs(kneeOff)) / 30f, 0f, 1f);
                turn = clampedAngle * Math.Clamp(KneeFollow, 0f, 1f) * weight * defined * edge * edge * (3f - 2f * edge);
            }
            // And the knee swings at a limb's speed, never a jump: the applied turn changes by at most MaxKneeSpeed (also
            // on the way back to none).
            var key = (rig, side);
            float maxStep = MaxKneeSpeed * MathF.PI / 180f * MathF.Max(_dt, 1e-3f);
            float was = _applied.GetValueOrDefault(key);
            turn = was + Math.Clamp(turn - was, -maxStep, maxStep);
            if (!float.IsFinite(turn)) turn = 0f;
            if (MathF.Abs(turn) > 1e-4f) _applied[key] = turn; else _applied.Remove(key);
            if (MathF.Abs(turn) > 1e-4f)
            {
                Quaternion footWorld = FABRIKSolverSystem.ComputeWorldRotation(foot);
                Quaternion spin = Quaternion.CreateFromAxisAngle(axis, turn);
                SetWorldRotation(thigh, Quaternion.Normalize(spin * FABRIKSolverSystem.ComputeWorldRotation(thigh)));
                SetWorldRotation(foot, footWorld); // the foot stays as it was; only the knee swings over it
            }
        }
        Last[(rig, side)] = (kneeOff, roll * 180f / MathF.PI);
    }

    private static void SetWorldRotation(Entity bone, Quaternion world)
    {
        Quaternion parent = SkeletonHierarchy.TryGetParent(bone, out var p) ? FABRIKSolverSystem.ComputeWorldRotation(p) : Quaternion.Identity;
        var q = Quaternion.Normalize(Quaternion.Inverse(parent) * world);
        if (float.IsFinite(q.W)) bone.Get<TransformComponent>().Rotation = q;
    }

    private static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        a = Vector3.Normalize(a); b = Vector3.Normalize(b);
        float d = Vector3.Dot(a, b);
        if (d > 0.99999f) return Quaternion.Identity;
        Vector3 c = Vector3.Cross(a, b);
        if (d < -0.9999f)
        {
            Vector3 o = MathF.Abs(a.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(a, o)), MathF.PI);
        }
        return Quaternion.Normalize(new Quaternion(c, 1f + d));
    }

    /// <summary>The angle (radians, -pi..pi) of <paramref name="q"/> about <paramref name="axis"/> (its twist part).</summary>
    private static float SignedAngle(Quaternion q, Vector3 axis)
    {
        axis = Vector3.Normalize(axis);
        Vector3 v = new(q.X, q.Y, q.Z);
        float proj = Vector3.Dot(v, axis);
        float a = 2f * MathF.Atan2(proj, q.W);
        if (a > MathF.PI) a -= 2f * MathF.PI;
        if (a < -MathF.PI) a += 2f * MathF.PI;
        return a;
    }
}
