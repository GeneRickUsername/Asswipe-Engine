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
/// The guard and the combat stance (Atk_Guard or the fighter's own guard key), sprung in and out, giving way to a strike
/// (<see cref="AttackAnimationSystem.UpperCover"/>), with the body lowered until the guard's feet stand.
/// </summary>
public sealed partial class ManeuverAnimationSystem
{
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

    private readonly RigMap<(float Weight, float Velocity)> _guard = new();

    /// <summary>Last frame's guard key weight (the player) (tests, debug).</summary>
    public float LastGuardWeight { get; private set; }

    private readonly RigMap<float> _guardApplied = new();
    private readonly RigMap<float> _guardHeight = new();

    /// <summary>How far (m) the guard's legs lowered the body this frame (tests, debug).</summary>
    public float GuardHeight(Entity rig) => _guardHeight.TryGetValue(rig, out var h) ? h : 0f;

    /// <summary>How much of the guard key a rig wore this frame (0..1): the stance its feet stand in.</summary>
    public float GuardWeight(Entity rig) => _guardApplied.TryGetValue(rig, out var k) ? k : 0f;

    private void PoseGuard(Entity rig, in CombatMovementComponent move, in PoseEvaluationEvent ev, bool record)
    {
        bool hasLoadout = rig.Has<Asswipe.Shared.Components.Combat.LoadoutComponent>();
        bool unarmed = !hasLoadout || rig.Get<Asswipe.Shared.Components.Combat.LoadoutComponent>().Current < 0;
        // Armed: the weapon graph's own guard (its pose and legs, set by the combat action) is held while blocking or squared
        // up, so the body takes the weapon's stance instead of standing slack with only the grip hand moved.
        bool armedGuard = !unarmed && rig.Has<Asswipe.Shared.Components.Combat.CombatActionComponent>()
            && rig.Get<Asswipe.Shared.Components.Combat.CombatActionComponent>().GuardPoseId is { Length: > 0 };
        bool notClimbing = move.Mode is not (MovementMode.Climb or MovementMode.LedgeHang or MovementMode.LedgeClimb);
        bool blocking = rig.Has<Asswipe.Shared.Components.Combat.CombatActionComponent>()
            && rig.Get<Asswipe.Shared.Components.Combat.CombatActionComponent>().Blocking
            && (unarmed || armedGuard) && notClimbing;
        // Combat stance: squared up to a nearby character (the target override), the fists come up too.
        blocking |= move.SquaredUp && (unarmed || armedGuard);
        if (!blocking && !_guard.ContainsKey(rig)) { _guardApplied.Remove(rig); if (record) LastGuardWeight = 0f; return; }
        var (w, v) = _guard.TryGetValue(rig, out var st) ? st : (0f, 0f);
        SpringDamper.Step(ref w, ref v, blocking ? 1f : 0f, GuardFrequency, GuardDamping, MathF.Max(0f, ev.DeltaTime));
        w = Math.Clamp(w, 0f, 1.1f);
        if (!blocking && w <= 1e-3f && MathF.Abs(v) < 1e-2f) { _guard.Remove(rig); _guardApplied.Remove(rig); if (record) LastGuardWeight = 0f; return; }
        _guard[rig] = (w, v);
        float k = Math.Clamp(w, 0f, 1f);
        // A strike owns the upper body: the guard gives way while it runs (it used to sit over the strike at full weight
        // in the combat stance, so the punch never left the guard and only the hit test knew it had been thrown).
        if (rig.Has<Asswipe.Shared.Components.Combat.CombatActionComponent>())
            k *= 1f - AttackAnimationSystem.UpperCover(rig.Get<Asswipe.Shared.Components.Combat.CombatActionComponent>());
        if (record) LastGuardWeight = k;
        // The guard the fighter is in (a pose graph can have several; one is picked at random), else the default key.
        string guardPose = rig.Has<Asswipe.Shared.Components.Combat.CombatActionComponent>()
            && rig.Get<Asswipe.Shared.Components.Combat.CombatActionComponent>().GuardPoseId is { Length: > 0 } own ? own : GuardPose;
        if (!unarmed)
        {
            ref readonly var ac = ref rig.Get<Asswipe.Shared.Components.Combat.CombatActionComponent>();
            bool upper = k > 0.001f && ac.GuardPoseId is { Length: > 0 } up && ev.Blend(up, k, ac.GuardLegsId is { Length: > 0 } ? RigPoseMath.IsUpperBody : RigPoseMath.IsUpperBodyAndHips);
            if (k > 0.001f && ac.GuardLegsId is { Length: > 0 } lg) ev.Blend(lg, k, RigPoseMath.IsLegsLayer);
            if (upper) _guardApplied[rig] = k; else _guardApplied.Remove(rig);
            _guardHeight.Remove(rig);
            return;
        }
        // The whole key: only the bones the guard pose owns move, so a guard that keys the hips (a side-on stance) or
        // places the feet keeps them instead of having the hips and legs masked off.
        if (k > 0.001f && !ev.Blend(guardPose, k, RigPoseMath.IsFullBody)) ev.Blend(GuardPose, k, RigPoseMath.IsFullBody);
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
    }
}
