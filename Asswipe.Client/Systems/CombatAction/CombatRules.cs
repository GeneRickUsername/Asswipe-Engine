using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Pure combat rules shared by the combat concept systems: limb and bone classification, body-frame directions, state and
/// move helpers, the attack roll's weapon lookup, and the state resets. No state and no ECS queries live here.
/// </summary>
public static class CombatRules
{
    // Resolve the authored limb once against the same mirror flag used by the pose graph.
    public static AttackLimb PhysicalLimb(Entity rig, AttackLimb limb) =>
        !NaturalWeaponsComponent.LeadsLeft(rig) ? limb : limb switch
        {
            AttackLimb.HandL => AttackLimb.HandR, AttackLimb.HandR => AttackLimb.HandL,
            AttackLimb.ElbowL => AttackLimb.ElbowR, AttackLimb.ElbowR => AttackLimb.ElbowL,
            AttackLimb.FootL => AttackLimb.FootR, AttackLimb.FootR => AttackLimb.FootL,
            AttackLimb.KneeL => AttackLimb.KneeR, AttackLimb.KneeR => AttackLimb.KneeL,
            _ => limb
        };

    public static bool LeftLimb(AttackLimb l) => l is AttackLimb.HandL or AttackLimb.FootL or AttackLimb.KneeL or AttackLimb.ElbowL;
    public static bool LegLimb(AttackLimb l) => l is AttackLimb.FootL or AttackLimb.FootR or AttackLimb.KneeL or AttackLimb.KneeR;

    /// <summary>The limb is the arm on that side: its hand or its elbow.</summary>
    public static bool ArmLimb(AttackLimb l, bool left) => l == (left ? AttackLimb.HandL : AttackLimb.HandR) || l == (left ? AttackLimb.ElbowL : AttackLimb.ElbowR);

    /// <summary>The limb of the body a move strikes with.</summary>
    public static Limb LimbOf(AttackLimb l) => LegLimb(l) ? (LeftLimb(l) ? Limb.LegL : Limb.LegR) : (LeftLimb(l) ? Limb.ArmL : Limb.ArmR);

    /// <summary>Nothing has hold of the limb (the body's own, not the mirrored one): not bound, not held, not holding or reaching.</summary>
    public static bool LimbFree(Entity e, AttackLimb limb)
    {
        var ev = new LimbCheckEvent(limb);
        EventBus.Raise(e, ref ev);
        return !ev.Cancelled;
    }

    public static bool IsLeftBone(string bone) => bone.EndsWith(".L", StringComparison.Ordinal);

    public static bool IsArm(string bone) => bone.Contains("arm", StringComparison.Ordinal) || bone.StartsWith("hand", StringComparison.Ordinal)
        || bone.StartsWith("finger", StringComparison.Ordinal) || bone.StartsWith("thumb", StringComparison.Ordinal);
    public static bool IsLeg(string bone) => bone.StartsWith("shin", StringComparison.Ordinal) || bone.StartsWith("thigh", StringComparison.Ordinal)
        || bone.StartsWith("foot", StringComparison.Ordinal);
    public static bool IsBody(string bone) => !IsArm(bone) && !bone.StartsWith("shoulder", StringComparison.Ordinal);

    public static float MassOf(Entity e) =>
        e.IsAlive() && e.Has<CombatMovementComponent>() ? e.Get<CombatMovementComponent>().Mass : 75f;

    public static Vector3 Up(in TransformComponent t) => Vector3.Transform(Vector3.UnitY, t.Rotation);
    public static Vector3 Facing(in TransformComponent t) => Vector3.Transform(Vector3.UnitZ, t.Rotation);

    public static float HeightOf(AttackHeight h) => h switch { AttackHeight.High => 1.5f, AttackHeight.Low => 0.45f, _ => 1.1f };

    public static void Enter(ref CombatActionComponent a, CombatActionState state, float length)
    {
        a.State = state;
        a.StateTime = 0f;
        a.StateLength = length;
        a.Feinting = false;
    }

    public static void EndChain(ref CombatActionComponent a)
    {
        if (a.ComboIndex > 0 || a.State != CombatActionState.Idle) a.ChainCount = Math.Max(a.ChainCount, a.ComboIndex + 1);
        a.State = CombatActionState.Idle;
        a.ComboIndex = 0;
        a.HeavyAttack = false;
        a.Countering = false;
        a.Feinting = false;
        a.ChainQueued = a.ThrowQueued = false;
    }

    public static void EndMoves(ref CombatActionComponent a)
    {
        a.QueuedStart = false;
        a.StrikeRolled = false;
        a.AutoSpot = null;
        a.State = CombatActionState.Idle;
        a.ComboIndex = 0;
        a.HeavyAttack = false;
        a.Countering = false;
        a.Feinting = false;
        a.ChainQueued = a.ThrowQueued = false;
    }

    /// <summary>The attack the action state is running (the pose graph node of the strike in play), or null.</summary>
    public static AttackDefinition? CurrentAttack(CombatWeaponPrototype? w, in CombatActionComponent a)
    {
        if (w == null) return null;
        w.ResolveGraph();
        return w.HasMoves ? w.Moves[Math.Clamp(a.ComboIndex, 0, w.Moves.Count - 1)] : null;
    }

    /// <summary>The attack <paramref name="e"/> is running: its weapon's graph move, or without a graph the combat style's
    /// technique (<see cref="CombatStyleComponent.ActiveTechnique"/>). Null when neither is out.</summary>
    public static AttackDefinition? CurrentAttack(Entity e, CombatWeaponPrototype? w, in CombatActionComponent a)
    {
        if (CurrentAttack(w, a) is { } move) return move;
        if (w == null || !TryStyleTechnique(e, out var spec)) return null;
        return StyleAttack(spec, e.Get<CombatStyleComponent>().CurrentCost(w.Kind != WeaponKind.Unarmed));
    }

    public static bool TryStyleTechnique(Entity e, out CombatTechniqueSpec spec)
    {
        spec = default;
        if (!e.Has<CombatStyleComponent>() || e.Get<CombatStyleComponent>().ActiveTechnique is not (not CombatTechniqueKind.None and var kind)) return false;
        spec = CombatStyleCatalog.SpecOf(kind);
        return true;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(CombatTechniqueKind, StyleFamiliarityCost), AttackDefinition> StyleAttacks = new();

    private static AttackDefinition StyleAttack(in CombatTechniqueSpec spec, in StyleFamiliarityCost cost)
    {
        var kind = spec.Kind;
        var costVal = cost;
        return StyleAttacks.GetOrAdd((kind, costVal), static key =>
        {
            var s = CombatStyleCatalog.SpecOf(key.Item1);
            var c = key.Item2;
            return new AttackDefinition
            {
                Name = s.Kind.ToString(),
                Windup = s.WindupSec * c.WindupMult,
                Active = s.ActiveSec,
                Recovery = s.RecoverySec * c.RecoveryMult,
                Limb = s.Limb,
                Height = s.Height,
                DamageScale = s.DamageScale * c.DamageMult,
                BalancePush = s.BalancePush * c.DamageMult,
                Kind = MoveKind.Strike,
                SpeedScale = 1f / MathF.Max(0.5f, c.WindupMult),
            };
        });
    }

    /// <summary>The attack has poses of its own to predict its path from (a combat style's technique has none).</summary>
    public static bool HasPoses(AttackDefinition atk) => atk.Pose.IsValid || atk.HasChain || atk.Upper != null || atk.Lower != null;

    public static bool CanThrow(CombatWeaponPrototype? w) =>
        w != null && (w.Throwable || w.Kind is WeaponKind.Blade or WeaponKind.Blunt or WeaponKind.Throwable);

    public static AttackDefinition? Node(CombatWeaponPrototype w, int i) => i >= 0 && i < w.PoseGraph.Count ? w.PoseGraph[i] : null;

    public static int GuardIndex(CombatWeaponPrototype w)
    {
        var g = w.GuardNode;
        return g == null ? -1 : w.PoseIndex(g.Name);
    }

    /// <summary>The guard pose a fighter is in (animation), or the graph's first guard.</summary>
    public static AttackDefinition? GuardNodeOf(CombatWeaponPrototype w, in CombatActionComponent a) =>
        a.GuardWeapon == w.ID && Node(w, a.GuardPose) is { Stage: PoseStage.Guard } g ? g : w.GuardNode;

    /// <summary>The pool a fighter can press into from a pose: its strikes and windups (the guard and recovery poses are
    /// reached by letting go, not by a press).</summary>
    public static IEnumerable<int> PressPool(CombatWeaponPrototype w, int from)
    {
        var node = Node(w, from) ?? w.GuardNode;
        if (node == null) yield break;
        foreach (var name in node.Next)
        {
            int i = w.PoseIndex(name);
            if (i >= 0 && w.PoseGraph[i].Stage is PoseStage.Strike or PoseStage.Windup) yield return i;
        }
    }

    public static bool CurrentAttackerActive(Entity attacker) =>
        attacker.Has<CombatActionComponent>() && attacker.Get<CombatActionComponent>().State == CombatActionState.Active;

    /// <summary>The seed a fighter draws from: the server's, or one made from the entity in single player.</summary>
    public static void EnsureSeed(Entity e, ref CombatActionComponent a)
    {
        if (a.Random.Seed != 0) return;
        a.Random.Seed = SharedRandom.Hash(0x5EEDu, (uint)e.Id) | 1u;
    }

    /// <summary>Where a character's body is: its pelvis while it lies in its ragdoll, else its root.</summary>
    public static Vector3D<double> BodyPosition(Entity o, in TransformComponent ot)
    {
        if (o.Has<RagdollComponent>() && o.Get<RagdollComponent>() is { HasRootBody: true } r && r.Mode is RagdollMode.Active or RagdollMode.Limp)
            return r.RootBodyPosition;
        return ot.Position;
    }

    /// <summary>A living opponent lying in its ragdoll (knocked down, out cold): only a kick reaches it.</summary>
    public static bool IsDown(Entity o) => SkeletonHierarchy.IsAlive(o) && TargetAwarenessSystem.IsDown(o);

    /// <summary>A limb's root joint and effector tip where the rig's bones are now (world), false when it has no such bones
    /// (or <see cref="MeleeSweepConfigComponent.SweepFollowsBones"/> is off) and the sweep falls back to the rebuilt pose.</summary>
    public static bool LiveLimb(Entity rig, string rootName, string tipName, out Vector3D<double> root, out Vector3D<double> tip)
    {
        root = tip = default;
        if (!(SkeletonHierarchy.IsAlive(rig) && rig.Has<MeleeSweepConfigComponent>() ? rig.Get<MeleeSweepConfigComponent>() : new MeleeSweepConfigComponent()).SweepFollowsBones) return false;
        var bones = SkeletonHierarchy.BoneMap(rig);
        if (!bones.TryGetValue(rootName, out var rootBone) || !bones.TryGetValue(tipName, out var tipBone)
            || !SkeletonHierarchy.IsAlive(rootBone) || !SkeletonHierarchy.IsAlive(tipBone)) return false;
        var rm = SkeletonHierarchy.ComputeWorldMatrix(rootBone);
        var tm = SkeletonHierarchy.ComputeWorldMatrix(tipBone);
        if (!SkeletonHierarchy.IsFinite(rm) || !SkeletonHierarchy.IsFinite(tm)) return false;
        root = rm.GetTranslation();
        tip = tm.GetTranslation();
        return true;
    }

    /// <summary>Drops from a swing's hit list everything the latest sweep did not touch, so a target can be hit again after the sweep leaves it.</summary>
    public static void ForgetUntouched<T>(List<T> hitThisSwing, HashSet<T> touched) => hitThisSwing.RemoveAll(t => !touched.Contains(t));

    /// <summary>Turns to face <paramref name="target"/> (the strike goes along the facing).</summary>
    public static void SquareUp(Entity e, Entity target)
    {
        if (target == Entity.Null || !e.Has<CombatMovementComponent>()) return;
        var me = e.Get<TransformComponent>().Position;
        var them = target.Get<TransformComponent>().Position;
        ref var move = ref e.Get<CombatMovementComponent>();
        Vector3 up = Up(e.Get<TransformComponent>());
        Vector3 to = (them - me).ToFloat();
        to -= up * Vector3.Dot(to, up);
        if (to.LengthSquared() < 1e-4f) return;
        move.Yaw = Asswipe.Shared.Systems.Movement.CombatMovementSystem.YawOf(up, to);
        ref var t = ref e.Get<TransformComponent>();
        t.Rotation = Asswipe.Shared.Systems.Movement.CombatMovementSystem.Orientation(up, move.Yaw);
    }

    public static void Weights(in CombatActionComponent a, out float strike) => AttackAnimationSystem.Weights(a, out _, out strike, out _);

    public static string EffectorBone(AttackLimb limb) => AttackAnimationSystem.EffectorBone(limb);

    public static bool IsKick(AttackDefinition atk) => atk.Limb is AttackLimb.FootL or AttackLimb.FootR or AttackLimb.KneeL or AttackLimb.KneeR;

    /// <summary>The auto-defence is a block (intercept or check) that has actually begun moving into the line.</summary>
    public static bool DefenseBlocks(in CombatActionComponent a) =>
        a.Defense is AutoDefense.Intercept or AutoDefense.Check && a.DefendFrom != Entity.Null && a.DefendTimer < 0f
        && (a.DefendWeight >= 0.25f || a.DefendVelocity > 0.05f) && a.DefendVelocity >= -0.05f;

    /// <summary>Vertical height line covered by a procedural combat guard posture.</summary>
    public static AttackHeight GuardLineOf(CombatGuardKind guard) => guard switch
    {
        CombatGuardKind.VomTag or CombatGuardKind.Ochs or CombatGuardKind.Kron
            or CombatGuardKind.Jodan or CombatGuardKind.Kasumi
            or CombatGuardKind.BoxingHighGuard or CombatGuardKind.MuayThaiLongGuard => AttackHeight.High,
        CombatGuardKind.Alber or CombatGuardKind.Nebenhut or CombatGuardKind.Schrankhut
            or CombatGuardKind.Gedan or CombatGuardKind.Waki
            or CombatGuardKind.WrestlingStance => AttackHeight.Low,
        _ => AttackHeight.Mid,
    };

    /// <summary>+1 when the defender's guard line already matches the incoming strike height, -1 when opposite (High vs Low), 0 when adjacent.</summary>
    public static int GuardLineMatch(CombatGuardKind guard, AttackHeight incoming)
    {
        var line = GuardLineOf(guard);
        if (line == incoming) return 1;
        if ((line == AttackHeight.High && incoming == AttackHeight.Low)
            || (line == AttackHeight.Low && incoming == AttackHeight.High)) return -1;
        return 0;
    }

    /// <summary>How far an attack reaches: the move's range or the fighter's combat reach, plus the configured margins.</summary>
    public static float ReachOf(in CombatWeaponryConfigComponent cfg, float combatReach, AttackDefinition atk) =>
        MathF.Max(atk.HasRange ? atk.MaxRange : 0f, combatReach + cfg.ReachMargin) + cfg.ReachPadding;
}
