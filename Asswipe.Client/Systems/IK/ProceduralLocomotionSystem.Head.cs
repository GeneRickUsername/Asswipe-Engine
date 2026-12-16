using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.IK;

/// <summary>
/// Head look (<see cref="HeadLookSettings"/>): the chain that ends at the head has no limb driving it, so without this its
/// target stays at the authored targetPosition and the solver drags the head there (the upper body folds over). Here the
/// target follows the committed pose's head, eased toward the look direction, with the head's rotation turned to face it.
/// In a combat move the move's own turn of the head (<see cref="Asswipe.Client.Systems.Animation.AttackAnimationSystem.HeadOffset"/>)
/// stays on top of the look, so the chest and head can point elsewhere during the move.
/// </summary>
public sealed partial class ProceduralLocomotionSystem
{
    [Dependency] private Asswipe.Client.Systems.Animation.AttackAnimationSystem _attackAnimation = default!;

    private readonly Dictionary<Entity, Vector3> _look = new();

    /// <summary>Last move offset kept on top of the head look per rig (degrees; tests, debug).</summary>
    public float LastMoveOffset(Entity rig) => _moveOffset.TryGetValue(rig, out var d) ? d : 0f;
    private readonly Dictionary<Entity, float> _moveOffset = new();

    /// <summary>Last look direction per rig (world, unit), for tests and debug.</summary>
    public IReadOnlyDictionary<Entity, Vector3> LastLook => _look;

    private void ApplyHeadLook(Entity rig, ref ProceduralLocomotionComponent loco, ref FabrikChainSourceComponent source,
        Dictionary<string, Entity> bones, Dictionary<string, BonePoseSample> working, IReadOnlyDictionary<string, BonePoseSample>? rest, Quaternion rootRot, float dt)
    {
        var settings = loco.Look;
        if (settings == null || string.IsNullOrEmpty(settings.Bone)) return;
        int chain = -1;
        for (int i = 0; i < source.Chains.Count; i++)
            if (string.Equals(source.Chains[i].EndEffectorBone, settings.Bone, StringComparison.Ordinal)) { chain = i; break; }
        if (chain < 0 || !bones.TryGetValue(settings.Bone, out var head) || !SkeletonHierarchy.IsAlive(head)) return;

        // The head where the animated pose has it. Not the committed transforms: IK bones are warm-started from last
        // frame's solve (AnimationEvaluationSystem.IkWarmStart), so reading them here would feed this frame's turn back
        // into the next one and the head would wind up. Rotation in the solver's convention (local rotations up the
        // hierarchy), so the target means what ApplySolvedRotations sets.
        if (!PosedWorld(head, working, out Vector3D<double> headPos, out Quaternion headRot)) return;

        var spec = source.Chains[chain];
        if (!settings.Enabled)
        {
            // Off: hold the pose (a target on the head itself, no rotation) instead of the stale authored target.
            spec.TargetPosition = headPos;
            spec.HasTargetRotation = false;
            source.Chains[chain] = spec;
            return;
        }

        Vector3 up = Vector3.Transform(Vector3.UnitY, rootRot);
        Vector3 forward = Vector3.Transform(Vector3.UnitZ, rootRot);
        Vector3 wanted = forward;
        if (rig.Has<AimComponent>())
        {
            ref var aim = ref rig.Get<AimComponent>();
            if (aim.Initialized && FabrikSolver.IsFinite(aim.Direction) && aim.Direction.LengthSquared() > 0.5f) wanted = Vector3.Normalize(aim.Direction);
        }
        // Close to another character, the head turns to face their head (TargetAwarenessSystem picks them).
        if (rig.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>())
        {
            var mv = rig.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>();
            if (mv.HasLookTarget)
            {
                Vector3 toHead = (mv.LookTarget - headPos).ToFloat();
                if (toHead.LengthSquared() > 1e-4f && FabrikSolver.IsFinite(toHead)) wanted = Vector3.Normalize(toHead);
            }
        }

        // A brain looks where it is looking (AiComponent.Look: its scan, or the enemy it turns to), with the head turned
        // well round from the pelvis; the torso takes half of it (LookAnimationSystem), the body stays put.
        float maxYaw = settings.MaxYaw;
        if (rig.Has<Asswipe.Shared.Components.AI.AiComponent>())
        {
            var ai = rig.Get<Asswipe.Shared.Components.AI.AiComponent>();
            if (ai.Look.LengthSquared() > 0.5f && FabrikSolver.IsFinite(ai.Look))
            {
                Vector3 look = Vector3.Normalize(ai.Look);
                // Keep the pitch toward a look target (an enemy's head), turn to the brain's look direction.
                float rise = mvLookRise(rig, headPos);
                wanted = Vector3.Normalize(look - up * Vector3.Dot(look, up) + up * rise);
                maxYaw = MathF.Max(maxYaw, AiHeadMaxYaw);
            }
        }

        // Limit the turn relative to the body (rig frame: +X left, +Y up, +Z forward).
        Vector3 local = Vector3.Transform(wanted, Quaternion.Inverse(rootRot));
        const float k = MathF.PI / 180f;
        float yaw = Math.Clamp(MathF.Atan2(local.X, local.Z), -maxYaw * k, maxYaw * k);
        float pitch = Math.Clamp(MathF.Asin(Math.Clamp(local.Y, -1f, 1f)), -settings.MaxPitchDown * k, settings.MaxPitchUp * k);
        Vector3 limited = Vector3.Transform(new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch)), rootRot);

        float ease = settings.Smoothing > 0f ? 1f - MathF.Exp(-settings.Smoothing * MathF.Max(0f, dt)) : 1f;
        Vector3 dir = _look.TryGetValue(rig, out var prev) && FabrikSolver.IsFinite(prev)
            ? Vector3.Normalize(Vector3.Lerp(prev, limited, ease))
            : limited;
        if (_look.Count > 512) _look.Clear();
        _look[rig] = dir;

        // Lean toward the look (none when the pose already faces it), and turn the head to face it.
        // Turn from where the posed head actually faces (overlays such as aiming already tilt the upper body), so the
        // head ends up facing the look direction instead of adding the look on top of the pose's own tilt. The head's
        // facing axis is the body forward in the rest pose, expressed in head space.
        Vector3 facing = forward;
        if (rest != null && PosedWorld(head, rest, out _, out Quaternion restRot))
        {
            Vector3 axis = Vector3.Transform(Vector3.Transform(forward, Quaternion.Inverse(restRot)), headRot);
            if (FabrikSolver.IsFinite(axis) && axis.LengthSquared() > 1e-6f) facing = Vector3.Normalize(axis);
        }
        // During a combat move the move's own turn of the head (and the chest under it) is an offset on top of the look,
        // not something the look undoes: the head ends up facing the look direction turned by the move's offset, so it
        // keeps the move's tilt and swing while it follows the target.
        Vector3 aimAt = dir;
        Quaternion moveOffset = _attackAnimation.HeadOffset(rig);
        if (MathF.Abs(moveOffset.W) < 0.99999f)
        {
            // Character space -> world: rootRot * offset * rootRot^-1.
            Quaternion world = Quaternion.Concatenate(Quaternion.Concatenate(Quaternion.Inverse(rootRot), moveOffset), rootRot);
            Vector3 offsetAim = Vector3.Transform(dir, world);
            if (FabrikSolver.IsFinite(offsetAim) && offsetAim.LengthSquared() > 1e-6f) aimAt = Vector3.Normalize(offsetAim);
            _moveOffset[rig] = 2f * MathF.Acos(Math.Clamp(MathF.Abs(moveOffset.W), 0f, 1f)) * 180f / MathF.PI;
        }
        else _moveOffset.Remove(rig);
        if (_moveOffset.Count > 512) _moveOffset.Clear();
        Quaternion turn = FromTo(facing, aimAt);
        spec.TargetPosition = headPos + ((aimAt - facing) * settings.Lean).ToDouble();
        spec.TargetRotation = Quaternion.Normalize(Quaternion.Concatenate(headRot, turn));
        spec.HasTargetRotation = true;
        spec.TargetIsSocket = false;
        source.Chains[chain] = spec;
    }

    /// <summary>How far round (degrees) a brain's head may turn from its body.</summary>
    public float AiHeadMaxYaw = 110f;

    /// <summary>The rise (tan of the pitch) toward the brain's target's head, or 0.</summary>
    private static float mvLookRise(Entity rig, Vector3D<double> headPos)
    {
        var ai = rig.Get<Asswipe.Shared.Components.AI.AiComponent>();
        if (ai.Target == Entity.Null || !SkeletonHierarchy.IsAlive(ai.Target) || !ai.Target.Has<TransformComponent>()) return 0f;
        if (!rig.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>()) return 0f;
        var mv = rig.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>();
        if (!mv.HasLookTarget) return 0f;
        Vector3 d = (mv.LookTarget - headPos).ToFloat();
        Vector3 up = Vector3.Transform(Vector3.UnitY, rig.Get<TransformComponent>().Rotation);
        float h = Vector3.Dot(d, up), r = (d - up * h).Length();
        return r > 0.2f ? Math.Clamp(h / r, -1.5f, 1.5f) : 0f;
    }

    /// <summary>World position and rotation of <paramref name="bone"/> from the evaluated pose (bones the pose has) and
    /// the current transforms (everything above the skeleton).</summary>
    private static bool PosedWorld(Entity bone, IReadOnlyDictionary<string, BonePoseSample> working, out Vector3D<double> position, out Quaternion rotation)
    {
        Matrix4X4<double> world = Matrix4X4<double>.Identity;
        Quaternion rot = Quaternion.Identity;
        Entity current = bone;
        for (int depth = 0; depth <= SkeletonHierarchy.MaxDepth && SkeletonHierarchy.IsAlive(current); depth++)
        {
            if (current.Has<TransformComponent>())
            {
                var t = current.Get<TransformComponent>();
                if (current.Has<BoneComponent>() && working.TryGetValue(current.Get<BoneComponent>().BoneName, out var sample))
                {
                    t.Position = sample.Position.ToDouble();
                    t.Rotation = Quaternion.Normalize(sample.Rotation);
                    t.Scale = sample.Scale;
                }
                world *= t.LocalMatrix;
                rot = Quaternion.Concatenate(rot, Asswipe.Systems.IK.FABRIKSolverSystem.SafeNormalize(t.Rotation));
            }
            if (!SkeletonHierarchy.TryGetParent(current, out Entity parent)) break;
            current = parent;
        }
        position = world.GetTranslation();
        rotation = Asswipe.Systems.IK.FABRIKSolverSystem.SafeNormalize(rot);
        return SkeletonHierarchy.IsFinite(world) && FabrikSolver.IsFinite(rotation);
    }

    private static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        float d = Vector3.Dot(a, b);
        if (d > 0.99999f) return Quaternion.Identity;
        Vector3 axis = Vector3.Cross(a, b);
        if (axis.LengthSquared() < 1e-10f) return Quaternion.Identity;
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(Math.Clamp(d, -1f, 1f)));
    }
}
