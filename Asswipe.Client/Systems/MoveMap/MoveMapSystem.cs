using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The move map and the synchronous guard.
///
/// <para><b>Move map.</b> A weapon with <see cref="CombatWeaponPrototype.Moves"/> fights from a map of moves instead of a fixed
/// combo. From the guard stance, attack (light) or heavy picks one of the starting moves by the button, the direction held
/// (forward, back, left, right) and the range to the opponent. Pressing again during a move queues the next press, and when
/// the move's recovery opens, the press picks from that move's <see cref="AttackDefinition.Next"/> links (a jab links on to
/// the cross, the hook or the kick, and so on). Every timing runs at the character's agility. Tuned by the fighter's
/// <see cref="MoveMapConfigComponent"/>.</para>
///
/// <para><b>Blocks.</b> Holding block (or the procedural block, see DefenseSystem) puts the forearm, shin or
/// weapon out into the blow's line; it only counts once it has got there, so a slow defender can be too late and the blow
/// lands. What happens when the two meet is the parry (ParrySystem).</para>
/// </summary>
public sealed class MoveMapSystem : EntitySystem
{
    [Dependency] private StrikePoseSystem _poses = default!;
    [Dependency] private CombatTargetSystem _targets = default!;
    [Dependency] private StrikeContactSystem _contact = default!;
    [Dependency] private WeaponReachSystem _reach = default!;

    public static MoveMapConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<MoveMapConfigComponent>() ? e.Get<MoveMapConfigComponent>() : new MoveMapConfigComponent();

    /// <summary>Last move picked (tests, debug): its name and whether it was chained from another.</summary>
    public (string Name, bool Chained) LastMove { get; internal set; } = (string.Empty, false);

    /// <summary>Last attack signal sent (tests, debug): attacker, target, the move and its time to impact (s).</summary>
    public (Entity From, Entity To, string Move, float Eta) LastSignal { get; private set; }

    /// <summary>Last unarmed choice (tests, debug): distance to the opponent (or -1) and whether it kicked.</summary>
    public (float Distance, bool Kick) LastUnarmedChoice { get; private set; } = (-1f, false);

    // =========================================================================================================
    // Picking moves
    // =========================================================================================================

    /// <summary>
    /// The best move among <paramref name="candidates"/> for a press: a move whose range window holds the opponent wins
    /// whatever the button; otherwise the button must match and the direction must match (exact or side beats any).
    /// Returns -1 when none fits. A pose graph picks differently (<see cref="StrikePoseSystem.PickPose"/>).
    /// </summary>
    public int PickMove(Entity e, CombatWeaponPrototype w, IEnumerable<int> candidates, MoveInput input, MoveDirection dir, AttackHeight? want = null)
    {
        if (w.IsPoseGraph) return _poses.PickPose(e, w, candidates, input, want);
        var cfg = Config(e);
        float dist = -1f;
        int best = -1;
        float bestScore = float.MinValue;
        // Someone lying on the floor in front: any press is a kick at them (fists don't reach the floor).
        float downDist = _targets.NearestOpponent(e, out Entity nearest);
        bool down = nearest != Entity.Null && CombatRules.IsDown(nearest) && downDist <= CombatTargetSystem.Config(e).DownKickRange;
        foreach (int i in candidates)
        {
            if (i < 0 || i >= w.Moves.Count) continue;
            var m = w.Moves[i];
            float score;
            if (down && m.Limb is AttackLimb.FootL or AttackLimb.FootR) { score = cfg.DownKickScore; goto scored; }
            if (m.HasRange)
            {
                if (dist < 0f) dist = _targets.NearestOpponent(e, out _);
                if (dist >= m.MinRange && dist <= m.MaxRange) { score = cfg.RangeScore; goto scored; }
            }
            if (w.InputOf(m) != input) continue;
            if (m.Direction == MoveDirection.Any) score = cfg.AnyDirectionScore;
            else if (m.Direction == dir || (m.Direction == MoveDirection.Side && dir is MoveDirection.Left or MoveDirection.Right)) score = cfg.DirectionScore;
            else continue;
            // A range move out of its window is only a fallback.
            if (m.HasRange) score -= cfg.OutOfWindowPenalty;
            scored:
            if (score > bestScore) { bestScore = score; best = i; }
        }
        return best;
    }

    /// <summary>A move's tier in the graph (<see cref="MoveTier.Auto"/>: a starter if it starts, else a chain attack).</summary>
    public static MoveTier TierOf(AttackDefinition m) => m.Tier != MoveTier.Auto ? m.Tier : m.Start ? MoveTier.Starter : MoveTier.Chain;

    /// <summary>The tier the links after a move of <paramref name="from"/>'s tier are: after a starter its variations,
    /// after a variation the chain attacks, after a chain attack more of them.</summary>
    public static MoveTier NextTier(MoveTier from) => from == MoveTier.Starter ? MoveTier.Variation : MoveTier.Chain;

    /// <summary>The moves this fighter can start from the guard: the starters, or in the clinch its own moves.</summary>
    private IEnumerable<int> Starters(CombatWeaponPrototype w) => Starters(w, Entity.Null);

    private IEnumerable<int> Starters(CombatWeaponPrototype w, Entity e)
    {
        bool clinched = e != Entity.Null && e.Has<CombatActionComponent>() && e.Get<CombatActionComponent>().ClinchWith != Entity.Null;
        for (int i = 0; i < w.Moves.Count; i++)
        {
            var m = w.Moves[i];
            // Clinched, every clinch move is a start (it is a short list of its own); outside, none is.
            if ((clinched ? m.Clinch : m.Start && !m.Clinch) && Available(e, m)) yield return i;
        }
    }

    /// <summary>
    /// The links after <paramref name="from"/>: its <see cref="AttackDefinition.Next"/> list, the tier after it first (a
    /// starter's variations, a variation's chain attacks); when none of that tier is listed, any listed link. In the clinch
    /// only clinch moves, outside it none.
    /// </summary>
    private IEnumerable<int> Links(CombatWeaponPrototype w, int from) => Links(w, from, Entity.Null);

    private IEnumerable<int> Links(CombatWeaponPrototype w, int from, Entity e)
    {
        if (from < 0 || from >= w.Moves.Count) yield break;
        bool clinched = e != Entity.Null && e.Has<CombatActionComponent>() && e.Get<CombatActionComponent>().ClinchWith != Entity.Null;
        var want = NextTier(TierOf(w.Moves[from]));
        _linkScratch.Clear();
        bool anyOfTier = false;
        foreach (var name in w.Moves[from].Next)
        {
            int i = w.MoveIndex(name);
            if (i < 0 || w.Moves[i].Clinch != clinched || !Available(e, w.Moves[i])) continue;
            _linkScratch.Add(i);
            anyOfTier |= TierOf(w.Moves[i]) == want;
        }
        foreach (int i in _linkScratch)
            if (!anyOfTier || TierOf(w.Moves[i]) == want) yield return i;
    }

    private readonly List<int> _linkScratch = new();

    /// <summary>
    /// Whether a clinch move can be done now: a grip needs its hand free, a pull (a hand trip) needs a grip to pull with.
    /// </summary>
    private static bool Available(Entity e, AttackDefinition m)
    {
        if (e == Entity.Null || !m.Clinch || !e.Has<CombatActionComponent>()) return true;
        byte hands = e.Get<CombatActionComponent>().GripHands;
        bool left = m.Limb is AttackLimb.HandL or AttackLimb.ElbowL;
        if (m.Kind == MoveKind.Grip) return (hands & (left ? 1 : 2)) == 0;
        if (m.Kind == MoveKind.Trip && m.Limb is AttackLimb.HandL or AttackLimb.HandR) return hands != 0;
        return true;
    }

    /// <summary>The moves offered after <paramref name="from"/> right now (tests, debug).</summary>
    public List<string> OfferedLinks(Entity e, CombatWeaponPrototype w, int from) => Links(w, from, e).Select(i => w.Moves[i].Name).ToList();

    public void StartMove(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, int index, bool chained)
    {
        _contact.Clear(e);
        a.QueuedStart = false;
        a.Blocking = false;
        a.ComboIndex = index;
        a.HeavyAttack = false;
        a.Countering = false;
        a.AimOverride = null;
        a.ChainQueued = a.ThrowQueued = false;
        a.ChainCount = chained ? a.ChainCount + 1 : 1;
        a.StrikeRate = 1f;
        a.AimWeight = 0f; a.AimOffset = Vector3.Zero; a.AimBone = null; a.AimLocked = false; a.PoseAim = false;
        var atk = w.Moves[index];
        LastMove = (atk.Name, chained);
        float d = _targets.NearestOpponent(e, out var target);
        a.StrikeTarget = target;
        // The body does not step in for a blow: a move reaches what it reaches, and the feet step through combat movement.
        LastUnarmedChoice = (target == Entity.Null ? -1f : d, atk.Limb is AttackLimb.FootL or AttackLimb.FootR);
        CombatRules.SquareUp(e, target);
        CombatRules.Enter(ref a, CombatActionState.Windup, AttackChain.Timing(atk).Windup);
        if (atk.Kind == MoveKind.Strike) SendAttackSignal(e, a, w, index, target, d);
    }

    /// <summary>
    /// The attack signal: the move goes out at an opponent it can reach (by the estimated distance), and the opponent is
    /// told who, with what, and how long until it lands (the windup and most of the strike, where it meets the body, at the attacker's agility). The
    /// defender's auto-defence then decides whether its arm or leg can get there in time (see StepDefense).
    /// </summary>
    private void SendAttackSignal(Entity e, in CombatActionComponent a, CombatWeaponPrototype w, int index, Entity target, float distance)
    {
        if (target == Entity.Null || !SkeletonHierarchy.IsAlive(target) || !target.Has<CombatActionComponent>()) return;
        var atk = w.Moves[index];
        var cfg = Config(e);
        float reach = CombatRules.ReachOf(CombatWeaponrySystem.Config(e), _reach.CombatReach(e, w), atk);
        if (distance > reach) return;
        var timing = AttackChain.Timing(atk);
        float eta = (timing.Windup + timing.Active * cfg.SignalStrikeShare) / MathF.Max(cfg.MinRate, a.Speed);
        ref var d = ref target.Get<CombatActionComponent>();
        d.SignalFrom = e;
        d.SignalMove = index;
        d.SignalEta = eta;
        d.SignalAge = 0f;
        LastSignal = (e, target, atk.Name, eta);
    }

    /// <summary>The move-map part of the combat step. True when it handled the state this frame.</summary>
    public bool StepMoves(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, in CombatActionIntent intent)
    {
        bool pressed = intent.Attack || intent.Heavy;
        var input = intent.Heavy ? MoveInput.Heavy : MoveInput.Light;
        switch (a.State)
        {
            case CombatActionState.Windup or CombatActionState.Active:
                if (pressed) { a.ChainQueued = true; a.QueuedInput = input; a.QueuedDirection = intent.Direction; }
                return false; // the shared windup / active code runs the move

            case CombatActionState.Recovery:
            {
                // One press is queued (the last one wins) and goes when this move has played out to its link point: a
                // linked move then, or, when the move has no link for it, a fresh start once the recovery is over.
                if (pressed) { a.ChainQueued = true; a.QueuedInput = input; a.QueuedDirection = intent.Direction; }
                if (a.ChainQueued && !a.QueuedStart && a.StateTime >= Config(e).LinkPoint * a.StateLength)
                {
                    int next = PickMove(e, w, Links(w, a.ComboIndex, e).ToList(), a.QueuedInput, a.QueuedDirection);
                    if (next >= 0) { StartMove(e, ref a, w, next, chained: true); return true; }
                    a.QueuedStart = true;
                }
                if (a.StateTime >= a.StateLength)
                {
                    bool queued = a.ChainQueued;
                    var qi = a.QueuedInput; var qd = a.QueuedDirection;
                    CombatRules.EndMoves(ref a);
                    if (queued)
                    {
                        int start = PickMove(e, w, Starters(w, e).ToList(), qi, qd);
                        if (start >= 0) StartMove(e, ref a, w, start, chained: false);
                    }
                }
                return true;
            }

            case CombatActionState.Idle:
            {
                if (!pressed || (a.Blocking && intent.Block)) return false;
                int start = PickMove(e, w, Starters(w, e).ToList(), input, intent.Direction);
                if (start < 0) return false;
                StartMove(e, ref a, w, start, chained: false);
                return true;
            }
        }
        return false;
    }
}
