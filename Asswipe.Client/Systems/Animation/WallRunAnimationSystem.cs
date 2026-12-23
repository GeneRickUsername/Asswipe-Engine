using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Movement;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Running on a wall: the body leans out from the wall about the hips (back from it going up) as far as the wall's push asks,
/// and the feet are IK on the face, a surveyor wheel in the run's direction. The hands
/// keep the run key's pump unless the key would put one into the wall.
///
/// <para>Split out of ManeuverAnimationSystem, which still calls these at the same points of its overlay and IK-overrides
/// stages (so the order of layers is unchanged). The tuning is the rig's <see cref="WallRunPoseConfigComponent"/>; the
/// springs and the distance run are its <see cref="WallRunPoseStateComponent"/>.</para>
/// </summary>
public sealed class WallRunAnimationSystem : EntitySystem
{
    /// <summary>Last frame's wall-run blend weight (tests, debug).</summary>
    public float LastWallWeight { get; private set; }
    /// <summary>Last frame's wall-run lean off the wall (degrees, the player) (tests, debug).</summary>
    public float LastWallLean { get; private set; }
    /// <summary>Last frame's wall-run limb targets: the feet (world), each foot's and hand's gap to the face (m) (tests, debug).</summary>
    public (Vector3 FootL, Vector3 FootR, float FootGap, float HandGap) LastWallLimbs { get; private set; }

    private const float Deg = MathF.PI / 180f;

    private static bool Has(Entity rig) => rig.Has<WallRunPoseConfigComponent>() && rig.Has<WallRunPoseStateComponent>();

    /// <summary>True while the rig owes a wall-run lean (on the wall, or easing off it).</summary>
    public bool IsLeaning(Entity rig) => Has(rig) && rig.Get<WallRunPoseStateComponent>().LeanActive;

    private float HipHeight(Entity rig, in WallRunPoseConfigComponent cfg, Dictionary<string, BonePoseSample> working) =>
        SkeletonHierarchy.BoneMap(rig).TryGetValue(cfg.HipsBone, out var hips)
            ? MathF.Max(cfg.HipFloor, RigPoseMath.CharPosition(rig, hips, working).Y)
            : cfg.HipFallback;

    /// <summary>Steps the lean spring (to 1 on the wall, to 0 off it). Returns its weight.</summary>
    public float StepLean(Entity rig, in CombatMovementComponent move, float dt)
    {
        if (!Has(rig)) return 0f;
        ref readonly var cfg = ref rig.Get<WallRunPoseConfigComponent>();
        ref var st = ref rig.Get<WallRunPoseStateComponent>();

        bool on = move.Mode == MovementMode.WallRun && move.WallNormal.LengthSquared() > 0.5f;
        if (!on && !st.LeanActive)
        {
            if (move.PlayerControlled) LastWallLean = 0f;
            st.Travel = 0f;
            return 0f;
        }
        if (!st.LeanActive)
        {
            st.LeanActive = true; st.Weight = 0f; st.Velocity = 0f; st.Normal = move.WallNormal; st.Distance = cfg.FallbackFaceDistance;
            st.BothFeetOn = false;
            // The foot on the wall's side steps on first (head-on: the left).
            Vector3 left = rig.Has<TransformComponent>() ? Vector3.Transform(Vector3.UnitX, rig.Get<TransformComponent>().Rotation) : Vector3.UnitX;
            st.LeadRight = Vector3.Dot(move.WallNormal, left) > 0.2f;
        }
        float w = st.Weight, v = st.Velocity;
        if (on) SpringDamper.Step(ref w, ref v, 1f, cfg.LeanFrequency, cfg.LeanDamping, MathF.Max(0f, dt));
        else SpringDamper.Step(ref w, ref v, 0f, cfg.LeanOutFrequency, 1f, MathF.Max(0f, dt));
        w = Math.Clamp(w, 0f, cfg.MaxWeight);
        Vector3 normal = on ? move.WallNormal : st.Normal;
        float distance = st.Distance;
        if (on && rig.Has<TransformComponent>())
        {
            var t = rig.Get<TransformComponent>();
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            var hips = (t.Position + (up * cfg.FaceRayHeight).ToDouble()).ToFloat();
            distance = Core.WorldQuery.RaycastWorld(hips, -normal, cfg.FaceRayLength, out var hit) ? hit.Distance : cfg.FallbackFaceDistance;
            // The feet's wheel turns with the speed in the wall plane.
            Vector3 vel = move.Velocity - normal * Vector3.Dot(move.Velocity, normal);
            st.Travel += vel.Length() * MathF.Max(0f, dt);
        }
        if (!on && w <= cfg.SettleWeight && MathF.Abs(v) < cfg.SettleVelocity)
        {
            st.LeanActive = false; st.Weight = 0f; st.Velocity = 0f; st.Travel = 0f;
            if (move.PlayerControlled) LastWallLean = 0f;
            return 0f;
        }
        if (w >= 0.99f) st.BothFeetOn = true;
        st.Weight = w; st.Velocity = v; st.Normal = normal; st.Distance = distance;
        return w;
    }

    /// <summary>
    /// The wall-run body lines up with the push of its feet: the wall's push out from the face added to the upward hold, so
    /// it leans off the wall by atan(push / gravity) about the hips (back from it going up). The wall's push fades as the run
    /// slows (<see cref="CombatMovementComponent.WallHold"/>) and with the lean spring as the body gets on and comes off; the
    /// lean along the wall is the movement's own acceleration tilt. The legs are not in the key: they are IK on the wall
    /// (<see cref="ClaimLimbs"/>), so the body reads as running on the wall, not walking beside it at a tilt.
    /// </summary>
    public void LeanOffWall(Entity rig, Entity rootBone, in CombatMovementComponent move, in PoseEvaluationEvent ev, float weight, bool record)
    {
        if (!Has(rig) || !rig.Has<TransformComponent>()) return;
        ref readonly var cfg = ref rig.Get<WallRunPoseConfigComponent>();
        var st = rig.Get<WallRunPoseStateComponent>();
        if (!st.LeanActive) return;
        Quaternion rigRot = rig.Get<TransformComponent>().Rotation;
        Vector3 n = Vector3.Transform(st.Normal, Quaternion.Inverse(rigRot));
        n.Y = 0f;
        if (n.LengthSquared() < 1e-6f) return;
        n = Vector3.Normalize(n);
        float k = Math.Clamp(move.WallVertical, 0f, 1f);
        float hip = HipHeight(rig, in cfg, ev.WorkingBones);
        float push = float.Lerp(cfg.SidePush, cfg.ClimbPush, k) * move.WallHold * weight;
        float lean = MathF.Atan(push / CombatMovementSystem.GravityOf(move)) / Deg;
        if (record) { LastWallLean = lean; LastWallWeight = weight; }
        // About up x n by +a the top turns toward n (away from the wall) and the feet toward the wall.
        Vector3 axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, n));
        RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.CreateFromAxisAngle(axis, lean * Deg),
            new Vector3(0f, hip, 0f), Vector3.Zero);
    }

    /// <summary>
    /// Wall-run limbs (secondary IK on the wall). The feet are claimed and run on the face: a surveyor wheel along the run's
    /// direction in the wall plane (along it, up it, or diagonally), landing below the hips; planted while the body passes
    /// over them, then swinging off the face and ahead. The hands keep the run key's arm pump, except that a hand the key
    /// would put into the wall is claimed and pushed back out to <see cref="WallRunPoseConfigComponent.HandClearance"/>. The
    /// claims blend with the lean spring, so the limbs come off the wall smoothly when the run ends. Getting on, one foot
    /// lands on the wall while the other is still leaving the floor.
    /// </summary>
    public void ClaimLimbs(Entity rig, in CombatMovementComponent move, List<FabrikChainSpec> chains)
    {
        if (!Has(rig) || !rig.Has<TransformComponent>()) return;
        ref readonly var cfg = ref rig.Get<WallRunPoseConfigComponent>();
        var st = rig.Get<WallRunPoseStateComponent>();
        if (!st.LeanActive || (st.Weight <= 0.02f && move.Mode != MovementMode.WallRun)) return;
        var bones = SkeletonHierarchy.BoneMap(rig);
        if (!bones.TryGetValue(cfg.HipsBone, out var hipsBone) || !SkeletonHierarchy.IsAlive(hipsBone)) return;
        float w = Math.Clamp(st.Weight, 0f, 1f);
        Vector3 n = Vector3.Normalize(st.Normal);
        var rt = rig.Get<TransformComponent>();
        Vector3 up = Vector3.Transform(Vector3.UnitY, rt.Rotation);
        Vector3 bodyLeft = Vector3.Transform(Vector3.UnitX, rt.Rotation);
        Vector3D<double> hipsD = SkeletonHierarchy.ComputeWorldMatrix(hipsBone).GetTranslation();
        Vector3 hips = hipsD.ToFloat();
        // The face: straight out from the hips (it may have ended a little below or past them; keep the last distance).
        float dist = Core.WorldQuery.RaycastWorld(hips, -n, cfg.FaceRayLength, out var hit) && Vector3.Dot(hit.Normal, n) > 0.8f ? hit.Distance : st.Distance;
        Vector3D<double> facePoint = hipsD - (n * dist).ToDouble();

        // Run direction in the wall plane, and the plane's down and sideways directions.
        Vector3 vel = move.Velocity - n * Vector3.Dot(move.Velocity, n);
        Vector3 down = -up - n * Vector3.Dot(-up, n);
        down = down.LengthSquared() > 1e-6f ? Vector3.Normalize(down) : -up;
        Vector3 runDir = vel.LengthSquared() > cfg.RunMinSpeedSq ? Vector3.Normalize(vel) : -down;
        Vector3 lateral = bodyLeft - n * Vector3.Dot(bodyLeft, n);
        lateral = lateral.LengthSquared() > 0.01f ? lateral : Vector3.Zero;

        float speed = vel.Length();
        // The wall gait (shared with the movement, which turns the run cycle at the same cadence): long steps at speed.
        float stride = WallGait.Step(speed, cfg.Stride);
        float cycle = 2f * stride;
        // The phase: the run cycle's own, so the feet land in time with the keys' arm pump (stance is [0, 0.5) for both);
        // without a locomotion component, the distance run on the wall.
        bool locoPhase = rig.Has<ProceduralLocomotionComponent>() && rig.Get<ProceduralLocomotionComponent>().CycleLengthOverride > 0f;
        float basePhase = locoPhase ? rig.Get<ProceduralLocomotionComponent>().CurrentPhase : st.Travel / cycle;
        float thickness = cfg.FootThickness, footLiftMax = cfg.FootLift, drop = cfg.FootDrop, halfGap = cfg.FootHalfGap;
        Vector3D<double> Foot(float side, float phaseOffset)
        {
            float phase = GaitSequenceSampler.Wrap01(basePhase + phaseOffset);
            float along, lift = 0f;
            if (phase < 0.5f) along = float.Lerp(stride * 0.5f, -stride * 0.5f, phase / 0.5f); // planted: the body passes over
            else
            {
                float u = (phase - 0.5f) / 0.5f;
                float e = u * u * u * (u * (u * 6f - 15f) + 10f);
                along = float.Lerp(-stride * 0.5f, stride * 0.5f, e);
                lift = MathF.Sin(u * MathF.PI) * footLiftMax;
            }
            Vector3 onFace = down * drop + runDir * along + lateral * (side * halfGap);
            return facePoint + (onFace + n * (thickness + lift)).ToDouble();
        }

        var footL = Foot(1f, 0f);
        var footR = Foot(-1f, cfg.FootRightPhase);
        float handGap = float.MaxValue;
        bool onWall = move.Mode == MovementMode.WallRun;
        for (int i = 0; i < chains.Count; i++)
        {
            var spec = chains[i];
            string bone = spec.EndEffectorBone ?? "";
            if (!bones.TryGetValue(bone, out var effector) || !SkeletonHierarchy.IsAlive(effector)) continue;
            var posed = SkeletonHierarchy.ComputeWorldMatrix(effector).GetTranslation();
            Vector3D<double> target;
            if (bone == cfg.FootLeftBone || bone == cfg.FootRightBone)
            {
                bool isLeft = bone == cfg.FootLeftBone;
                float footWeight = st.BothFeetOn ? w : Math.Clamp(isLeft != st.LeadRight ? w * 2f : w * 2f - 1f, 0f, 1f);
                target = posed + ((isLeft ? footL : footR) - posed) * footWeight;
                // Blending on or off, the lean can put the keyed foot past the face: never aim the foot into the wall.
                float gap = Vector3.Dot((target - facePoint).ToFloat(), n);
                if (gap < thickness && footWeight > 0f) target += (n * (thickness - gap)).ToDouble();
            }
            else if (bone == cfg.HandLeftBone || bone == cfg.HandRightBone)
            {
                // Out of the wall: never nearer the face than the clearance.
                float gap = Vector3.Dot((posed - facePoint).ToFloat(), n);
                if (onWall) handGap = MathF.Min(handGap, gap);
                float pushOut = cfg.HandClearance - gap;
                if (pushOut <= -cfg.HandReleaseMargin) continue; // well clear: the key keeps it
                target = posed + (n * MathF.Max(0f, pushOut)).ToDouble();
            }
            else continue;
            spec.TargetPosition = target;
            spec.HasTargetRotation = false;
            spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
        }
        if (move.PlayerControlled && onWall)
        {
            float footGap = MathF.Min(Vector3.Dot((footL - facePoint).ToFloat(), n), Vector3.Dot((footR - facePoint).ToFloat(), n));
            LastWallLimbs = (footL.ToFloat(), footR.ToFloat(), footGap, handGap == float.MaxValue ? 1f : handGap);
        }
    }
}
