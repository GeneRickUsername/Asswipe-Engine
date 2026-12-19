using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Keeps the posed body out of nearby walls (secondary IK for the whole body). The body comes to rest at
/// <see cref="Asswipe.Shared.Components.Movement.CombatMovementComponent.WallClearance"/> from a wall, but a key, a stride or the
/// acceleration tilt can still put a head, a shoulder or a knee past the face. The upper body leans back from the wall about
/// the feet just enough to clear it, then whatever is still in (knees, hips, elbows) shifts the body out. The hands are pushed
/// out at IkOverrides.
///
/// <para>Split out of ManeuverAnimationSystem, which still calls these at the same points. The tuning is the rig's
/// <see cref="WallAvoidConfigComponent"/>; the faces found this frame are its <see cref="WallAvoidStateComponent"/>.</para>
/// </summary>
public sealed class WallAvoidAnimationSystem : EntitySystem
{
    [Dependency] private RigGroundingSystem _grounding = default!;

    /// <summary>Last frame's wall correction (the player): lean back (degrees) and shift (m) (tests, debug).</summary>
    public (float Lean, float Shift) LastWallAvoid { get; private set; }

    private static bool Has(Entity rig) => rig.Has<WallAvoidConfigComponent>() && rig.Has<WallAvoidStateComponent>();

    /// <summary>Forgets the faces found last frame (they are found again when the correction applies).</summary>
    public void ClearNear(Entity rig)
    {
        if (!rig.Has<WallAvoidStateComponent>()) return;
        rig.Get<WallAvoidStateComponent>().Walls?.Clear();
    }

    /// <summary>Finds the wall faces within reach of the body (rays round it at the configured heights).</summary>
    private List<(Vector3D<double> Point, Vector3 Normal)> FindNearWalls(Entity rig, in WallAvoidConfigComponent cfg, ref WallAvoidStateComponent st)
    {
        var list = st.Walls ??= new();
        list.Clear();
        if (!rig.Has<TransformComponent>()) return list;
        var t = rig.Get<TransformComponent>();
        Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
        int rays = Math.Max(1, cfg.RayCount);
        foreach (float h in cfg.RayHeights)
        {
            Vector3 origin = (t.Position + (up * h).ToDouble()).ToFloat();
            for (int i = 0; i < rays; i++)
            {
                float a = i * 2f * MathF.PI / rays;
                Vector3 dir = Vector3.Transform(new Vector3(MathF.Sin(a), 0f, MathF.Cos(a)), t.Rotation);
                if (!Core.WorldQuery.RaycastWorld(origin, dir, cfg.RayLength, out var hit) || MathF.Abs(Vector3.Dot(hit.Normal, up)) > cfg.MaxFloorDot) continue;
                var point = (origin + dir * hit.Distance).ToDouble();
                bool known = false;
                foreach (var (p, n) in list)
                    if (Vector3.Dot(n, hit.Normal) > cfg.SameNormalDot && MathF.Abs(Vector3.Dot((point - p).ToFloat(), n)) < cfg.SamePlaneDistance) { known = true; break; }
                if (!known) list.Add((point, Vector3.Normalize(hit.Normal)));
            }
        }
        return list;
    }

    /// <summary>
    /// Leans the upper body back from each nearby face about the feet just enough to clear it, then shifts the body out by
    /// whatever is still in.
    /// </summary>
    public void KeepOffWalls(Entity rig, Entity rootBone, in PoseEvaluationEvent ev, bool record)
    {
        if (!Has(rig)) return;
        ref readonly var cfg = ref rig.Get<WallAvoidConfigComponent>();
        ref var state = ref rig.Get<WallAvoidStateComponent>();
        var walls = FindNearWalls(rig, in cfg, ref state);
        if (record) LastWallAvoid = (0f, 0f);
        if (walls.Count == 0) return;
        var frame = PoseAuthoring.GetRigFrame(rig);
        Quaternion toChar = Quaternion.Inverse(frame.Rotation);
        var bones = SkeletonHierarchy.BoneMap(rig);
        float leanTotal = 0f, shiftTotal = 0f;
        foreach (var (point, normal) in walls)
        {
            Vector3 p = frame.ToLocal(point);
            Vector3 n = Vector3.Transform(normal, toChar);
            n.Y = 0f;
            if (n.LengthSquared() < 1e-4f) continue;
            n = Vector3.Normalize(n);

            // Lean the upper body back from the face, about the feet.
            float lean = 0f;
            foreach (string b in cfg.UpperBones)
            {
                if (!bones.TryGetValue(b, out var bone)) continue;
                Vector3 c = RigPoseMath.CharPosition(rig, bone, ev.WorkingBones);
                float pen = cfg.BoneClearance - Vector3.Dot(c - p, n);
                if (pen <= 0f || c.Y < cfg.MinLeanJointHeight) continue;
                lean = MathF.Max(lean, MathF.Asin(Math.Clamp(pen / c.Y, 0f, cfg.MaxLeanSin)));
            }
            lean = MathF.Min(lean, cfg.MaxLean * MathF.PI / 180f);
            if (lean > 1e-4f)
            {
                Vector3 axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, n)); // +angle turns the top toward n
                RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.CreateFromAxisAngle(axis, lean), Vector3.Zero, Vector3.Zero);
                leanTotal += lean;
            }

            // Shift the body out by whatever is still in.
            float shift = 0f;
            foreach (string b in cfg.LowerBones.Concat(cfg.UpperBones))
            {
                if (!bones.TryGetValue(b, out var bone)) continue;
                Vector3 c = RigPoseMath.CharPosition(rig, bone, ev.WorkingBones);
                shift = MathF.Max(shift, cfg.BoneClearance - Vector3.Dot(c - p, n));
            }
            shift = MathF.Min(shift, cfg.MaxShift);
            if (shift > 1e-4f)
            {
                RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.Identity, Vector3.Zero, n * shift);
                shiftTotal += shift;
            }
        }
        if (record) LastWallAvoid = (leanTotal * 180f / MathF.PI, shiftTotal);
    }

    /// <summary>A hand the pose puts nearer a wall face than the clearance is claimed and pushed back out.</summary>
    public void PushHandsOut(Entity rig, List<FabrikChainSpec> chains)
    {
        if (!Has(rig)) return;
        ref readonly var cfg = ref rig.Get<WallAvoidConfigComponent>();
        var walls = rig.Get<WallAvoidStateComponent>().Walls;
        if (walls == null || walls.Count == 0) return;
        float clearance = cfg.BoneClearance;
        var bones = SkeletonHierarchy.BoneMap(rig);
        for (int i = 0; i < chains.Count; i++)
        {
            var spec = chains[i];
            if (spec.Claimed || Array.IndexOf(cfg.HandBones, spec.EndEffectorBone) < 0) continue;
            if (!bones.TryGetValue(spec.EndEffectorBone, out var effector) || !SkeletonHierarchy.IsAlive(effector)) continue;
            var posed = SkeletonHierarchy.ComputeWorldMatrix(effector).GetTranslation();
            var target = posed;
            bool near = false;
            foreach (var (point, n) in walls)
            {
                float gap = Vector3.Dot((target - point).ToFloat(), n);
                if (gap > clearance + cfg.HandSlack) continue;
                near = true;
                if (gap < clearance) target += (n * (clearance - gap)).ToDouble();
            }
            if (!near) continue;
            spec.TargetPosition = target;
            spec.HasTargetRotation = false;
            spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
        }
    }
}
