using Asswipe.Shared.Events.Roll;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.EntityEffects;
using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The pose graph (<see cref="CombatWeaponPrototype.PoseGraph"/>): fighting is moving from pose to pose.
/// <list type="bullet">
/// <item>At the <b>guard</b>, a press picks a pose from the guard's pool by its button, the direction held and the range
/// (<see cref="MoveMapSystem.PickMove"/>): attack picks a strike, which goes straight out (the move into it is the hit window); heavy
/// picks a windup, which loads first. A windup loaded from the guard is a <b>heavy attack</b>
/// (<see cref="PoseGraphConfigComponent.HeavyMassScale"/>, <see cref="PoseGraphConfigComponent.HeavyPowerScale"/>).</item>
/// <item>A <b>windup</b> carries on by itself into the first strike in its pool.</item>
/// <item>A <b>strike</b> that is out holds for its <see cref="AttackDefinition.Hold"/>; a press (queued at any point of the
/// blow) then moves it on to a pose from the strike's own, smaller pool, which can be another strike, a windup or a
/// recovery pose. Nothing pressed, it goes back to its <see cref="AttackDefinition.ReturnTo"/> (the guard).</item>
/// </list>
/// Every move between two poses takes the target's time (or the source's per-target time) at the fighter's agility. The
/// action state follows the pose being moved to: Windup into a windup, Active into a strike, Recovery on the way back.
/// <see cref="CombatActionComponent.PoseFrom"/> and <see cref="CombatActionComponent.PoseTo"/> say which two poses the
/// body is between (AttackAnimationSystem blends them), and <see cref="CombatActionComponent.ComboIndex"/> is the strike
/// in play (the one a windup leads to), which the hit, the aim, the block and the attack signal all read.
/// </summary>
public sealed class PoseGraphSystem : EntitySystem
{
    [Dependency] private MoveMapSystem _moves = default!;
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private CombatTargetSystem _targets = default!;
    [Dependency] private MeleeSweepSystem _sweep = default!;
    [Dependency] private EntityEffectSystem _effects = default!;

    public static PoseGraphConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<PoseGraphConfigComponent>() ? e.Get<PoseGraphConfigComponent>() : new PoseGraphConfigComponent();

    /// <summary>Last pose transition (tests, debug): from, to, and its time (s at agility 1001).</summary>
    public (string From, string To, float Time) LastPoseStep { get; private set; } = (string.Empty, string.Empty, 0f);
    /// <summary>The last windup thrown from the guard as a heavy attack (tests, debug).</summary>
    public string LastHeavy { get; private set; } = string.Empty;

    private readonly Random _guardRandom = new();
    /// <summary>Last guard picked for a fighter (tests, debug): who, and the guard's name.</summary>
    public (Entity Fighter, string Guard) LastGuardPick { get; private set; }

    /// <summary>
    /// The guard <paramref name="e"/> is in: picked at random among the graph's guards the first time (and again for a new
    /// weapon), then kept until a strike returns it to another.
    /// </summary>
    public int GuardOf(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w)
    {
        if (!(a.GuardWeapon == w.ID && a.GuardPose >= 0 && a.GuardPose < w.PoseGraph.Count && w.PoseGraph[a.GuardPose].Stage == PoseStage.Guard))
        {
            var guards = w.GuardIndices().ToList();
            a.GuardWeapon = w.ID;
            a.GuardPose = guards.Count == 0 ? -1 : guards[_guardRandom.Next(guards.Count)];
            if (a.GuardPose >= 0) LastGuardPick = (e, w.PoseGraph[a.GuardPose].Name);
        }
        a.GuardPoseId = a.GuardPose >= 0 && w.PoseGraph[a.GuardPose].Pose.IsValid ? w.PoseGraph[a.GuardPose].Pose.Id : null;
        a.GuardLegsId = a.GuardPose >= 0 && w.PoseGraph[a.GuardPose].HasLegs ? w.PoseGraph[a.GuardPose].LegsPose.Id : null;
        return a.GuardPose;
    }

    /// <summary>The poses a fighter can press into from where it is now (tests, debug, the visualizer).</summary>
    public List<string> OfferedPoses(Entity e, CombatWeaponPrototype w)
    {
        w.ResolveGraph();
        int at = -1;
        if (e.Has<CombatActionComponent>())
        {
            ref var a = ref e.Get<CombatActionComponent>();
            at = a.State == CombatActionState.Idle ? GuardOf(e, ref a, w) : a.PoseTo;
        }
        if (at < 0) at = CombatRules.GuardIndex(w);
        return CombatRules.PressPool(w, at).Select(i => w.PoseGraph[i].Name).ToList();
    }

    /// <summary>The pose-graph part of the combat step. True when it handled the state this frame.</summary>
    public bool StepGraph(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, in CombatActionIntent intent)
    {
        w.ResolveGraph();
        var cfg = Config(e);
        int guard = GuardOf(e, ref a, w);
        bool pressed = intent.Attack || intent.Heavy;
        var input = intent.Heavy ? MoveInput.Heavy : MoveInput.Light;
        if (pressed && a.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery)
        {
            a.ChainQueued = true; a.QueuedInput = input; a.QueuedDirection = intent.Direction; a.QueuedHeight = intent.TargetHeight;
        }

        switch (a.State)
        {
            case CombatActionState.Idle:
            {
                a.PoseFrom = a.PoseTo = guard;
                if (!pressed || (a.Blocking && intent.Block)) return false;
                int next = _moves.PickMove(e, w, CombatRules.PressPool(w, guard).ToList(), input, intent.Direction, intent.TargetHeight);
                if (next < 0) return false;
                GoTo(e, ref a, w, next, chained: false);
                return true;
            }

            case CombatActionState.Windup:
            {
                if (a.StateTime < a.StateLength) return true;
                // Loaded: on into the strike it leads to.
                var from = CombatRules.Node(w, a.PoseTo);
                var strike = CombatRules.Node(w, a.ComboIndex);
                if (from == null || strike == null) { CombatRules.EndMoves(ref a); return true; }
                a.PoseFrom = a.PoseTo;
                a.PoseTo = a.ComboIndex;
                float t = CombatWeaponPrototype.EdgeTime(from, strike, _weaponry.ModifiersOf(e).Speed);
                LastPoseStep = (from.Name, strike.Name, t);
                CombatRules.Enter(ref a, CombatActionState.Active, MathF.Max(cfg.MinEdgeTime, t));
                (a.HitThisSwing ??= new List<Entity>()).Clear();
                _sweep.BeginSwing(e, w, a);
                RollStrike(e, ref a, w);
                return true;
            }

            case CombatActionState.Active:
                return false; // the shared code runs the blow (lunge, sweep), then the recovery

            case CombatActionState.Recovery:
            {
                // A feint has nothing to link on from: back to the guard it came from, then a press starts afresh.
                var at = a.Feinting ? null : CombatRules.Node(w, a.PoseTo);
                float hold = at?.Hold ?? 0f;
                // Held out for the strike's hold, then a queued press moves on to a pose from this pose's own pool.
                if (a.ChainQueued && !a.Feinting && a.StateTime >= hold)
                {
                    int next = _moves.PickMove(e, w, CombatRules.PressPool(w, a.PoseTo).ToList(), a.QueuedInput, a.QueuedDirection, a.QueuedHeight);
                    if (next >= 0) { GoTo(e, ref a, w, next, chained: true); return true; }
                }
                if (a.StateTime >= a.StateLength)
                {
                    // Back where it returns to (the guard): a press that found nothing in the strike's pool starts afresh.
                    bool queued = a.ChainQueued;
                    var qi = a.QueuedInput; var qd = a.QueuedDirection; var qh = a.QueuedHeight;
                    // Back to the guard it is in, or to the other guard the strike names (it is in that one from now on).
                    var backNode = at != null ? w.ReturnNode(at, CombatRules.Node(w, guard)) : null;
                    int back = backNode != null ? w.PoseIndex(backNode.Name) : -1;
                    if (backNode is { Stage: PoseStage.Guard } && back >= 0) { a.GuardPose = back; LastGuardPick = (e, backNode.Name); }
                    CombatRules.EndMoves(ref a);
                    a.PoseFrom = a.PoseTo = back >= 0 ? back : guard;
                    if (queued)
                    {
                        int next = _moves.PickMove(e, w, CombatRules.PressPool(w, a.PoseTo).ToList(), qi, qd, qh);
                        if (next >= 0) GoTo(e, ref a, w, next, chained: false);
                    }
                }
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The attack/defense roll, made once when a strike launches (armed or bare-handed): the attacker's roll against the
    /// nearest opponent in reach, each with their flat modifiers. Contact only applies the result (see ParrySystem.TryParry).
    /// </summary>
    private void RollStrike(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w)
    {
        a.StrikeRolled = false;
        a.GuardError = 0f;
        float dist = _targets.NearestOpponent(e, out Entity target);
        var cfg = Config(e);
        if (target == Entity.Null || dist > MathF.Max(w.Reach, cfg.RollReachFloor) + cfg.RollReachSlack) return;
        var roll = _weaponry.RollAttack(ref a.Random, e, target);
        a.StrikeRolled = true; a.StrikeLands = roll.Lands; a.StrikeDefender = target;
        ApplyFumble(roll, e, target);
        // One stable misread for the exchange. A close win primarily costs the guard time.
        if (roll.Lands)
            a.GuardError = roll.Outcome switch
            {
                RollOutcome.DefenderFumble => 1f,
                RollOutcome.CriticalHit => 0.85f,
                _ => 0.2f + 0.55f * Math.Clamp((roll.AttackRoll - roll.DefenseRoll) / 60f, 0f, 1f)
            };
        var shown = new ContestRollEvent { Kind = ContestKind.Skill, First = e, Second = target, FirstValue = roll.AttackRoll, SecondValue = roll.DefenseRoll };
        EventBus.Send(ref shown);
    }

    /// <summary>A fumble happens to whoever fumbled: the entry its score picks from that side's fumble table, as entity effects.</summary>
    private void ApplyFumble(CombatRollResult roll, Entity attacker, Entity defender)
    {
        var (who, tableId) = roll.Outcome switch
        {
            RollOutcome.AttackerFumble => (attacker, FumbleTablePrototype.AttackerId),
            RollOutcome.DefenderFumble => (defender, FumbleTablePrototype.DefenderId),
            _ => (Entity.Null, string.Empty),
        };
        if (who == Entity.Null || Proto.TryIndex<FumbleTablePrototype>(tableId) is not { } table) return;
        if (table.Pick(roll.FumbleScore) is { } entry) _effects.Apply(entry.Effects, new EntityEffectArgs(who));
    }

    /// <summary>Starts the move from the pose the fighter is at to pose <paramref name="index"/>.</summary>
    public void GoTo(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, int index, bool chained)
    {
        var node = w.PoseGraph[index];
        int fromIndex = a.PoseTo >= 0 ? a.PoseTo : GuardOf(e, ref a, w);
        var from = CombatRules.Node(w, fromIndex) ?? node;
        float t = CombatWeaponPrototype.EdgeTime(from, node, _weaponry.ModifiersOf(e).Speed);
        if (node.Stage == PoseStage.Windup)
        {
            var strike = w.AutoStrike(node);
            int strikeIndex = strike != null ? w.PoseIndex(strike.Name) : -1;
            if (strikeIndex < 0) return;
            _moves.StartMove(e, ref a, w, strikeIndex, chained);
            // Loaded from the guard, the blow is a heavy one (more mass and drive behind it); loaded on from a strike in a
            // chain it is not.
            a.HeavyAttack = CombatWeaponPrototype.IsHeavyStart(CombatRules.Node(w, fromIndex), node);
            if (a.HeavyAttack) LastHeavy = node.Name;
            CombatRules.Enter(ref a, CombatActionState.Windup, MathF.Max(Config(e).MinEdgeTime, t));
        }
        else
        {
            _moves.StartMove(e, ref a, w, index, chained);
            CombatRules.Enter(ref a, CombatActionState.Active, MathF.Max(Config(e).MinEdgeTime, t));
            (a.HitThisSwing ??= new List<Entity>()).Clear();
            _sweep.BeginSwing(e, w, a);
            RollStrike(e, ref a, w);
        }
        a.PoseFrom = fromIndex;
        a.PoseTo = index;
        LastPoseStep = (from.Name, node.Name, t);
        _moves.LastMove = (node.Name, chained);
    }
}
