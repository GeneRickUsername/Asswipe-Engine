using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;
using Asswipe.Shared.Events.Roll;
using Asswipe.Systems.IK;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>What binds and grapples measure on two fighters, and how they roll against each other. No state.</summary>
public static class CloseQuarters
{
    private static readonly string[] BonesL = { "upper_arm.L", "forearm.L", "hand.L" };
    private static readonly string[] BonesR = { "upper_arm.R", "forearm.R", "hand.R" };

    /// <summary>The arm's bones on a humanoid rig: upper arm, forearm, hand.</summary>
    public static string[] ArmBones(bool left) => left ? BonesL : BonesR;

    /// <summary>On its feet and in its senses.</summary>
    public static bool Able(Entity e)
    {
        if (!SkeletonHierarchy.IsAlive(e) || !e.Has<CombatMovementComponent>() || !e.Has<CombatActionComponent>() || !ActRules.CanAct(e)) return false;
        if (e.Has<RagdollComponent>() && e.Get<RagdollComponent>().Mode is RagdollMode.Active or RagdollMode.Limp) return false;
        ref readonly var move = ref e.Get<CombatMovementComponent>();
        if (move.Mode == MovementMode.Disabled || !move.Grounded || move.GettingUp || move.Woozy > 0.25f) return false;
        return !(e.Has<HitReactionComponent>() && e.Get<HitReactionComponent>().KnockedDown);
    }

    public static Vector3 Up(Entity e) => Vector3.Normalize(CombatRules.Up(e.Get<TransformComponent>()));

    /// <summary>From <paramref name="a"/> toward <paramref name="b"/> across the ground.</summary>
    public static Vector3 Across(Entity a, Entity b)
    {
        Vector3 d = Between(a, b);
        return d.LengthSquared() > 1e-8f ? Vector3.Normalize(d) : Vector3.UnitX;
    }

    public static float Distance(Entity a, Entity b) => Between(a, b).Length();

    private static Vector3 Between(Entity a, Entity b)
    {
        Vector3 d = (b.Get<TransformComponent>().Position - a.Get<TransformComponent>().Position).ToFloat();
        Vector3 up = Up(a);
        return d - up * Vector3.Dot(d, up);
    }

    public static float MassOf(Entity e) => MathF.Max(20f, CombatRules.MassOf(e));

    public static float Strength(Entity e, Limb a, Limb b) =>
        AttributesComponent.StrengthOf(e) * 0.5f * (LimbConditionComponent.StrengthOf(e, a) + LimbConditionComponent.StrengthOf(e, b));

    /// <summary>The shoulder in the world and the arm's length from it to the hand.</summary>
    public static bool TryArm(Entity e, bool left, out Vector3D<double> shoulder, out Vector3D<double> hand, out float length)
    {
        shoulder = hand = default; length = 0f;
        var bones = SkeletonHierarchy.BoneMap(e);
        var n = ArmBones(left);
        if (!bones.TryGetValue(n[0], out var u) || !bones.TryGetValue(n[1], out var f) || !bones.TryGetValue(n[2], out var h)) return false;
        if (!SkeletonHierarchy.IsAlive(u) || !SkeletonHierarchy.IsAlive(f) || !SkeletonHierarchy.IsAlive(h)) return false;
        shoulder = SkeletonHierarchy.ComputeWorldMatrix(u).GetTranslation();
        var elbow = SkeletonHierarchy.ComputeWorldMatrix(f).GetTranslation();
        hand = SkeletonHierarchy.ComputeWorldMatrix(h).GetTranslation();
        length = (float)((shoulder - elbow).Length + (elbow - hand).Length);
        return length > 1e-3f;
    }

    /// <summary>
    /// Brings a hand to <paramref name="goal"/> (world) from where the pose has it, by <paramref name="weight"/> (0..1, eased).
    /// Called at <see cref="PoseEvaluationStage.IkPriority"/>, so no guard or strike pose takes the arm back.
    /// Auto-creates the hand chain if missing and clears PoseLock so FABRIK reliably pins onto the opponent's socket.
    /// </summary>
    public static void PlaceHand(in PoseEvaluationEvent ev, bool left, Vector3D<double> goal, float weight, Quaternion? turn = null)
    {
        var e = ev.RootEntity;
        string name = ArmBones(left)[2];
        if (!e.Has<FabrikChainSourceComponent>() || !SkeletonHierarchy.BoneMap(e).TryGetValue(name, out var hand)) return;
        ref var source = ref e.Get<FabrikChainSourceComponent>();
        source.Chains ??= new List<FabrikChainSpec>();
        var chains = source.Chains;

        int idx = -1;
        for (int i = 0; i < chains.Count; i++)
        {
            if (chains[i].EndEffectorBone == name) { idx = i; break; }
        }
        if (idx < 0)
        {
            chains.Add(new FabrikChainSpec
            {
                EndEffectorBone = name,
                MaxChainLength = 2,
                Iterations = 10,
                Tolerance = 0.001f,
                TargetRotation = Quaternion.Identity,
                ResolvedEntities = new List<Entity>(3)
            });
            idx = chains.Count - 1;
        }

        Vector3 posed = RigPoseMath.CharPosition(e, hand, ev.WorkingBones);
        if (!float.IsFinite(posed.X + posed.Y + posed.Z)) return;
        var from = RigPoseMath.ToWorld(e, posed);
        float w = Math.Clamp(weight, 0f, 1f);
        w = w * w * (3f - 2f * w);
        var chain = chains[idx];
        chain.TargetPosition = from + (goal - from) * w;
        chain.HasTargetRotation = turn != null;
        if (turn is { } to) chain.TargetRotation = Quaternion.Slerp(FABRIKSolverSystem.ComputeWorldRotation(hand), to, w);
        chain.TargetIsSocket = false;
        chain.PoseLock = 0f;
        chain.Claimed = true;
        chains[idx] = chain;
    }

    /// <summary>An opposed roll of <paramref name="kind"/>, shown over the fighters. The margin is the actor's.</summary>
    public static int Contest(Entity actor, Entity other, RollKind kind, int actorBonus, int otherBonus)
    {
        ref var a = ref actor.Get<CombatActionComponent>();
        CombatRules.EnsureSeed(actor, ref a);
        var random = a.Random;
        int mine = RollRules.For(actor, other, kind, actorBonus).Roll(ref random);
        int theirs = RollRules.For(other, actor, kind, otherBonus).Roll(ref random);
        actor.Get<CombatActionComponent>().Random = random;
        var shown = new ContestRollEvent { Kind = ContestKind.Attribute, First = actor, Second = other, FirstValue = mine, SecondValue = theirs };
        EventBus.Send(ref shown);
        return mine - theirs;
    }
}
