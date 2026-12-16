using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Extensions;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Climbing a wall (block / climb held at a wall): the Ledge_Hang key under it (arms up, body close in), and all four
/// limbs on the face by IK. They step in diagonal pairs (left hand with right foot, then right hand with left foot), each a
/// surveyor wheel along the way the body climbs: planted while the body moves past, then lifting off the face and reaching
/// ahead. Up, down, sideways or diagonally, the same wheel turns in that direction.
/// </summary>
public sealed partial class ManeuverAnimationSystem
{
    /// <summary>Climb key spring: natural frequency (Hz) and damping ratio.</summary>
    public float ClimbFrequency = 4f;
    public float ClimbDamping = 0.8f;
    /// <summary>Weight of the Ledge_Hang key under the climbing limbs.</summary>
    public float ClimbHangWeight = 0.75f;
    /// <summary>Length of one hand or foot move (m), how far a moving limb comes off the face (m).</summary>
    public float ClimbStep = 0.36f;
    public float ClimbLift = 0.1f;
    /// <summary>Where the limbs hold, character space (+X left, +Y up), and how far off the face their centres are (m).</summary>
    public Vector2 ClimbHandRest = new(0.24f, 1.85f);
    public Vector2 ClimbFootRest = new(0.16f, 0.35f);
    public float ClimbHandOffFace = 0.05f, ClimbFootOffFace = 0.08f;

    private readonly Dictionary<Entity, (float Weight, float Velocity, Vector2 Direction, float Distance)> _climb = new();

    /// <summary>Last frame's climb (the player): key weight, and the four limb targets in character space (tests, debug).</summary>
    public float LastClimbWeight { get; private set; }
    public (Vector3 HandL, Vector3 HandR, Vector3 FootL, Vector3 FootR) LastClimbLimbs { get; private set; }

    /// <summary>Blends the climbing key in or out. True while it owns the pose (the other layers stay off).</summary>
    private bool PoseClimb(Entity rig, in CombatMovementComponent move, in PoseEvaluationEvent ev, bool record)
    {
        bool on = move.Mode == MovementMode.Climb;
        if (!on && !_climb.ContainsKey(rig)) { if (record) LastClimbWeight = 0f; return false; }
        var st = _climb.TryGetValue(rig, out var prev) ? prev : (0f, 0f, new Vector2(0f, 1f), move.ClimbDistance);
        float w = st.Item1, v = st.Item2;
        SpringDamper.Step(ref w, ref v, on ? 1f : 0f, ClimbFrequency, ClimbDamping, MathF.Max(0f, ev.DeltaTime));
        w = Math.Clamp(w, 0f, 1.05f);
        Vector2 dir = st.Item3;
        // Character-space direction of the climb (+X is the body's left: the velocity's "right" is -X).
        Vector2 vel = new(-move.ClimbVelocity.X, move.ClimbVelocity.Y);
        if (on && vel.LengthSquared() > 0.01f) dir = Vector2.Normalize(vel);
        float dist = st.Item4;
        if (on && rig.Has<TransformComponent>())
        {
            var t = rig.Get<TransformComponent>();
            Vector3 up = Vector3.Transform(Vector3.UnitY, t.Rotation);
            var hips = (t.Position + (up * 1.0f).ToDouble()).ToFloat();
            if (Core.WorldQuery.RaycastWorld(hips, -move.WallNormal, 1.5f, out var hit)) dist = hit.Distance;
        }
        if (!on && w <= 1e-3f && MathF.Abs(v) < 1e-2f) { _climb.Remove(rig); if (record) LastClimbWeight = 0f; return false; }
        _climb[rig] = (w, v, dir, dist);
        if (_climb.Count > 512) _climb.Clear();
        float k = Math.Clamp(w, 0f, 1f);
        if (record) LastClimbWeight = k;
        if (k > 0.001f) ev.BlendPose(LedgeHangPose, k * ClimbHangWeight);
        return on;
    }

    /// <summary>Puts the hands and feet on the face (claimed chains), stepping in diagonal pairs as the body climbs.</summary>
    private void ClaimClimbLimbs(Entity rig, in CombatMovementComponent move, List<FabrikChainSpec> chains)
    {
        if (!_climb.TryGetValue(rig, out var st) || st.Weight <= 0.02f) return;
        float w = Math.Clamp(st.Weight, 0f, 1f);
        Vector2 dir = st.Direction;
        float face = st.Distance; // the face, character +Z from the body centre
        float cycle = 2f * MathF.Max(0.05f, ClimbStep);
        float travel = move.ClimbTravel.X + move.ClimbTravel.Y;
        float speed = move.ClimbVelocity.Length();
        float liftScale = Math.Clamp(speed / 0.4f, 0f, 1f);

        Vector3 Limb(Vector2 rest, float offFace, float phaseOffset)
        {
            float phase = Wrap01(travel / cycle + phaseOffset);
            float along, lift = 0f;
            if (phase < 0.5f) along = float.Lerp(ClimbStep * 0.5f, -ClimbStep * 0.5f, phase / 0.5f);
            else
            {
                float u = (phase - 0.5f) / 0.5f;
                float e = u * u * u * (u * (u * 6f - 15f) + 10f);
                along = float.Lerp(-ClimbStep * 0.5f, ClimbStep * 0.5f, e);
                lift = MathF.Sin(u * MathF.PI) * ClimbLift * liftScale;
            }
            Vector2 p = rest + dir * along;
            return new Vector3(p.X, p.Y, face - offFace - lift);
        }

        var handL = Limb(ClimbHandRest, ClimbHandOffFace, 0f);
        var handR = Limb(ClimbHandRest with { X = -ClimbHandRest.X }, ClimbHandOffFace, 0.5f);
        var footL = Limb(ClimbFootRest, ClimbFootOffFace, 0.5f);
        var footR = Limb(ClimbFootRest with { X = -ClimbFootRest.X }, ClimbFootOffFace, 0f);
        if (move.PlayerControlled) LastClimbLimbs = (handL, handR, footL, footR);

        var bones = Bones(rig);
        for (int i = 0; i < chains.Count; i++)
        {
            var spec = chains[i];
            Vector3 local;
            switch (spec.EndEffectorBone)
            {
                case "hand.L": local = handL; break;
                case "hand.R": local = handR; break;
                case "foot.L": local = footL; break;
                case "foot.R": local = footR; break;
                default: continue;
            }
            var target = RigPoseMath.ToWorld(rig, local);
            if (w < 0.999f && bones.TryGetValue(spec.EndEffectorBone, out var effector) && SkeletonHierarchy.IsAlive(effector))
            {
                var posed = SkeletonHierarchy.ComputeWorldMatrix(effector).GetTranslation();
                target = posed + (target - posed) * w;
            }
            spec.TargetPosition = target;
            spec.HasTargetRotation = false;
            spec.TargetIsSocket = false;
            spec.Claimed = true;
            chains[i] = spec;
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Unarmed guard (block / climb held away from a wall)
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>The unarmed guard key: fists up in front of the face. A guard pose that keys the hips or places the feet
    /// (Atk_GuardAlt: the hips turned side-on, the feet bladed) brings those too; the gait's foot targets take the stance
    /// from the posed feet (ProceduralLocomotionSystem), so moving in it is the combat shuffle.</summary>
    public const string GuardPose = "Atk_Guard";
    /// <summary>Guard spring: natural frequency (Hz) and damping ratio (the hands snap up, with a little give).</summary>
    public float GuardFrequency = 7f;
    public float GuardDamping = 0.8f;

    private readonly Dictionary<Entity, (float Weight, float Velocity)> _guard = new();

    /// <summary>Last frame's guard key weight (the player) (tests, debug).</summary>
    public float LastGuardWeight { get; private set; }

    private readonly Dictionary<Entity, float> _guardApplied = new();
    private readonly Dictionary<Entity, float> _guardHeight = new();

    /// <summary>How far (m) the guard's legs lowered the body this frame (tests, debug).</summary>
    public float GuardHeight(Entity rig) => _guardHeight.TryGetValue(rig, out var h) ? h : 0f;

    /// <summary>How much of the guard key a rig wore this frame (0..1): the stance its feet stand in.</summary>
    public float GuardWeight(Entity rig) => _guardApplied.TryGetValue(rig, out var k) ? k : 0f;

    private void PoseGuard(Entity rig, in CombatMovementComponent move, in PoseEvaluationEvent ev, bool record)
    {
        bool blocking = rig.Has<Asswipe.Shared.Components.Combat.CombatActionComponent>()
            && rig.Get<Asswipe.Shared.Components.Combat.CombatActionComponent>().Blocking
            && rig.Has<Asswipe.Shared.Components.Combat.LoadoutComponent>() && rig.Get<Asswipe.Shared.Components.Combat.LoadoutComponent>().Current < 0
            && move.Mode is not (MovementMode.Climb or MovementMode.LedgeHang or MovementMode.LedgeClimb);
        // Combat stance: squared up to a nearby character (the target override), the fists come up too.
        blocking |= move.SquaredUp && (!rig.Has<Asswipe.Shared.Components.Combat.LoadoutComponent>() || rig.Get<Asswipe.Shared.Components.Combat.LoadoutComponent>().Current < 0);
        if (!blocking && !_guard.ContainsKey(rig)) { _guardApplied.Remove(rig); if (record) LastGuardWeight = 0f; return; }
        var (w, v) = _guard.TryGetValue(rig, out var st) ? st : (0f, 0f);
        SpringDamper.Step(ref w, ref v, blocking ? 1f : 0f, GuardFrequency, GuardDamping, MathF.Max(0f, ev.DeltaTime));
        w = Math.Clamp(w, 0f, 1.1f);
        if (!blocking && w <= 1e-3f && MathF.Abs(v) < 1e-2f) { _guard.Remove(rig); _guardApplied.Remove(rig); if (record) LastGuardWeight = 0f; return; }
        _guard[rig] = (w, v);
        if (_guard.Count > 512) _guard.Clear();
        float k = Math.Clamp(w, 0f, 1f);
        // A strike owns the upper body: the guard gives way while it runs (it used to sit over the strike at full weight
        // in the combat stance, so the punch never left the guard and only the hit test knew it had been thrown).
        if (rig.Has<Asswipe.Shared.Components.Combat.CombatActionComponent>())
            k *= 1f - AttackAnimationSystem.UpperCover(rig.Get<Asswipe.Shared.Components.Combat.CombatActionComponent>());
        if (record) LastGuardWeight = k;
        // The guard the fighter is in (a pose graph can have several; one is picked at random), else the default key.
        string guardPose = rig.Has<Asswipe.Shared.Components.Combat.CombatActionComponent>()
            && rig.Get<Asswipe.Shared.Components.Combat.CombatActionComponent>().GuardPoseId is { Length: > 0 } own ? own : GuardPose;
        // The whole key: only the bones the guard pose owns move, so a guard that keys the hips (a side-on stance) or
        // places the feet keeps them instead of having the hips and legs masked off.
        if (k > 0.001f && (ev.Lookup.TryGet(guardPose, out var guard) || ev.Lookup.TryGet(GuardPose, out guard)))
            RigPoseMath.BlendMasked(ev.WorkingBones, guard, k, RigPoseMath.IsFullBody);
        if (k > 0.001f) _guardApplied[rig] = k; else _guardApplied.Remove(rig);
        // The guard's legs set its height: a pose authored with the feet up off the floor under standing-height hips
        // (Atk_GuardAlt's wide, bladed stance) lowers the body until its feet stand (GroundedFootHeight: both feet when
        // they are at about the same height, else the lower one), so the stance sinks into bent knees instead of the legs
        // hanging in the air.
        _guardHeight.Remove(rig);
        if (k > 0.001f && RootBone(rig) is var root && root != Entity.Null)
        {
            float drop = GroundedFootHeight(rig, ev, out float rest) - rest;
            if (float.IsFinite(drop) && MathF.Abs(drop) > 0.0005f)
            {
                drop = Math.Clamp(drop, -0.1f, 0.6f);
                RigPoseMath.TransformRoot(rig, root, ev.WorkingBones, Quaternion.Identity, Vector3.Zero, new Vector3(0f, -drop, 0f));
                _guardHeight[rig] = drop;
            }
        }
        if (_guardHeight.Count > 512) _guardHeight.Clear();
        if (_guardApplied.Count > 512) _guardApplied.Clear();
    }
}
