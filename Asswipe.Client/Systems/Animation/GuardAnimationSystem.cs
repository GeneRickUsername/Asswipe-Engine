using Asswipe.Shared.Combat;
using Asswipe.Shared.Events.Body;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Extensions;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// The guard and the combat stance (Atk_Guard or the fighter's own guard key), sprung in and out, giving way to a strike
/// (<see cref="AttackAnimationSystem.UpperCover"/>), with the body lowered until the guard's feet stand.
///
/// <para>Split out of ManeuverAnimationSystem, which still calls <see cref="PoseGuard"/> at the same point of its overlay
/// stage. The tuning is the rig's <see cref="GuardPoseConfigComponent"/>; the spring is its <see cref="GuardPoseStateComponent"/>.</para>
/// </summary>
public sealed class GuardAnimationSystem : EntitySystem
{
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private WieldSystem _wield = default!;
    [Dependency] private RigGroundingSystem _grounding = default!;

    /// <summary>Last frame's guard key weight (the player) (tests, debug).</summary>
    public float LastGuardWeight { get; private set; }

    /// <summary>How far (m) the guard's legs lowered the body this frame (tests, debug).</summary>
    public float GuardHeight(Entity rig) => rig.Has<GuardPoseStateComponent>() ? rig.Get<GuardPoseStateComponent>().Height : 0f;

    /// <summary>How much of the guard key a rig wore this frame (0..1): the stance its feet stand in.</summary>
    public float GuardWeight(Entity rig) => rig.Has<GuardPoseStateComponent>() ? rig.Get<GuardPoseStateComponent>().Applied : 0f;

    private readonly Dictionary<string, BonePoseSample> _outgoing = new(StringComparer.Ordinal);

    [Dependency] private FirearmStanceSystem _firearms = default!;

    private bool Apply(in PoseEvaluationEvent frame, GuardStance stance, float weight)
    {
        if (string.IsNullOrEmpty(stance.Pose)) return false;
        var layer = frame with { MirrorPoses = stance.Mirror };
        if (FirearmStanceSystem.Owns(stance.Pose)) return _firearms.Blend(layer, stance.Pose, weight);
        if (!stance.Armed) return layer.Blend(stance.Pose, weight, RigPoseMath.IsFullBody);
        bool separateLegs = stance.Legs is { Length: > 0 };
        bool upper = layer.Blend(stance.Pose, weight, separateLegs ? RigPoseMath.IsUpperBody : RigPoseMath.IsUpperBodyAndHips);
        if (separateLegs) layer.Blend(stance.Legs!, weight, RigPoseMath.IsLegsLayer);
        return upper;
    }

    private bool BlendStance(in PoseEvaluationEvent frame, ref GuardPoseStateComponent state,
        GuardStance next, float seconds, float weight)
    {
        if (next != state.Current)
        {
            // Reversing a hand switch continues from the same point on the curve.
            bool reverse = state.Transition < 1f && state.Previous == next;
            state.Previous = state.Current;
            state.Current = next;
            state.Transition = reverse ? 1f - state.Transition : 0f;
        }
        state.Transition = seconds <= 0f ? 1f :
            Math.Clamp(state.Transition + MathF.Max(frame.DeltaTime, 0f) / seconds, 0f, 1f);
        if (state.Transition >= 1f) return Apply(frame, next, weight);

        float t = state.Transition;
        float blend = t * t * (3f - 2f * t);
        // Start each mask from the same locomotion pose, including bones only one stance keys.
        _outgoing.Clear();
        foreach (var bone in frame.WorkingBones) _outgoing.Add(bone.Key, bone.Value);
        var outgoing = frame with { WorkingBones = _outgoing };
        Apply(outgoing, state.Previous, weight);
        bool applied = Apply(frame, next, weight);
        PoseMath.BlendInto(frame.WorkingBones, _outgoing, 1f - blend);
        _outgoing.Clear();
        return applied;
    }

    public void PoseGuard(Entity rig, in CombatMovementComponent move, in PoseEvaluationEvent ev, bool record)
    {
        if (!rig.Has<GuardPoseConfigComponent>() || !rig.Has<GuardPoseStateComponent>()) return;
        ref readonly var cfg = ref rig.Get<GuardPoseConfigComponent>();
        ref var st = ref rig.Get<GuardPoseStateComponent>();

        var action = rig.Has<CombatActionComponent>() ? rig.Get<CombatActionComponent>() : default;
        var held = _wield.WieldedId(rig);
        bool unarmed = held == null;
        bool attacking = action.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery;
        // The cached guard id may still belong to fists on the first frame after a draw.
        var weapon = held != null ? _weaponry.ForGrip(rig, held) : null;
        var guard = weapon is { IsPoseGraph: true } ? CombatRules.GuardNodeOf(weapon, action) : null;
        string? pose = unarmed
            ? (action.GuardWeapon == NaturalWeaponsComponent.UnarmedOf(rig).Id ? action.GuardPoseId : null) ?? cfg.Pose.Id
            : guard?.Pose.Id;
        bool firearm = weapon?.Kind == WeaponKind.Firearm ||
            (rig.Has<Asswipe.Shared.Components.Weapons.FirearmComponent>() && rig.Get<Asswipe.Shared.Components.Weapons.FirearmComponent>().Drawn);
        // Unified pure-procedural combat (ProceduralAnimationSystem.Combat) replaces legacy Atk_Guard & pose-graph melee guards;
        // GuardAnimationSystem now handles firearms via FirearmStanceSystem (and legacy rigs without CombatStyleComponent).
        if (!firearm && rig.Has<CombatStyleComponent>())
        {
            st.Applied = 0f;
            st.Height = 0f;
            if (record) LastGuardWeight = 0f;
            return;
        }
        if (firearm && !attacking) pose = FirearmStanceSystem.Select(rig, move);
        bool hasPose = !string.IsNullOrEmpty(pose);
        bool armedGuard = !unarmed && hasPose;
        bool handsFree = move.Mode is not (MovementMode.Swim or MovementMode.Sit or MovementMode.Climb or MovementMode.Scramble or MovementMode.LedgeHang or MovementMode.LedgeClimb);
        // Keep the weapon stance beneath a free swing through recovery. This grants no blocking state.
        bool blocking = handsFree && hasPose && (unarmed || armedGuard)
            && (firearm || action.Blocking || move.SquaredUp || (armedGuard && attacking))
            && ActRules.CanAct(rig, ActKind.Guard);
        if (!blocking && !st.Active) { st.Applied = 0f; if (record) LastGuardWeight = 0f; return; }
        float w = st.Active ? st.Weight : 0f, v = st.Active ? st.Velocity : 0f;
        SpringDamper.Step(ref w, ref v, blocking ? 1f : 0f, cfg.Frequency, cfg.Damping, MathF.Max(0f, ev.DeltaTime));
        w = Math.Clamp(w, 0f, cfg.MaxWeight);
        if (!blocking && w <= cfg.SettleWeight && MathF.Abs(v) < cfg.SettleVelocity)
        {
            st = default;
            if (record) LastGuardWeight = 0f;
            return;
        }
        st.Active = true; st.Weight = w; st.Velocity = v;
        float k = Math.Clamp(w, 0f, 1f);
        // A strike owns the upper body: the guard gives way while it runs (it used to sit over the strike at full weight
        // in the combat stance, so the punch never left the guard and only the hit test knew it had been thrown).
        if (rig.Has<CombatActionComponent>())
            k *= 1f - AttackAnimationSystem.UpperCover(rig.Get<CombatActionComponent>());
        if (record) LastGuardWeight = k;
        var stance = new GuardStance(pose, guard?.HasLegs == true ? guard.LegsPose.Id : null, !unarmed, NaturalWeaponsComponent.LeadsLeft(rig));
        // Never crossfade a punch guard into a weapon attack. Same-weapon hand swaps still blend.
        if (armedGuard && attacking && (!st.Current.Armed || (st.Transition < 1f && !st.Previous.Armed)))
        {
            st.Current = st.Previous = stance;
            st.Transition = 1f;
        }
        st.Height = 0f;
        st.Applied = k > cfg.MinBlendWeight && BlendStance(ev, ref st, stance, cfg.TransitionSeconds, k) ? k : 0f;
        if (!unarmed && pose is not (FirearmStanceSystem.Pose or FirearmStanceSystem.Ready) && st.Transition >= 1f) return;
        // The guard's legs set its height: a pose authored with the feet up off the floor under standing-height hips
        // (Atk_GuardAlt's wide, bladed stance) lowers the body until its feet stand (GroundedFootHeight: both feet when
        // they are at about the same height, else the lower one), so the stance sinks into bent knees instead of the legs
        // hanging in the air.
        if (k > cfg.MinBlendWeight && _grounding.RootBone(rig) is var root && root != Entity.Null)
        {
            float drop = _grounding.GroundedFootHeight(rig, ev, out float rest) - rest;
            if (float.IsFinite(drop) && MathF.Abs(drop) > cfg.MinDrop)
            {
                drop = Math.Clamp(drop, -cfg.MaxRaise, cfg.MaxDrop);
                RigPoseMath.TransformRoot(rig, root, ev.WorkingBones, Quaternion.Identity, Vector3.Zero, new Vector3(0f, -drop, 0f));
                st.Height = drop;
            }
        }
    }
}
