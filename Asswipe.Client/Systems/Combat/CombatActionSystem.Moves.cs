using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The move map and the synchronous guard.
///
/// <para><b>Move map.</b> A weapon with <see cref="CombatWeaponPrototype.Moves"/> fights from a map of moves instead of a fixed
/// combo. From the guard stance, attack (light) or heavy picks one of the starting moves by the button, the direction held
/// (forward, back, left, right) and the range to the opponent. Pressing again during a move queues the next press, and when
/// the move's recovery opens, the press picks from that move's <see cref="AttackDefinition.Next"/> links (a jab links on to
/// the cross, the hook or the kick, and so on). Every timing runs at the character's agility.</para>
///
/// <para><b>Block clash.</b> Holding block (or the procedural block, see CombatActionSystem.Defense) puts the forearm or
/// shin out into the blow's line over the weapon's <see cref="CombatWeaponPrototype.GuardRaiseTime"/> at the defender's
/// agility; it only counts once there, so a slow defender can be too late and the blow lands. When an unarmed blow meets
/// it, the two limbs clash, the attacker's strength (times the move's power) against the defender's (times the guard's,
/// half again for a shin), ratio r. The blow keeps v·(r − 1)/(r + 1) of its speed: equal strengths stop it on the guard
/// (held there for the move's bind time), a stronger attacker drives on through, slowed (the rest of its damage goes into
/// the body behind, by the square of the speed left), and a stronger defender knocks it back, always slower than it came
/// (the striking limb rebounds and the attacker staggers).</para>
/// </summary>
public sealed partial class CombatActionSystem
{
    /// <summary>Last clash (tests, debug): the outcome, the strength ratio, and the bind rail's world point.</summary>
    public (ClashOutcome Outcome, float Ratio, Vector3D<double> Point) LastClash { get => _lastClash; private set { _lastClash = value; ClashCount++; } }
    private (ClashOutcome, float, Vector3D<double>) _lastClash;
    /// <summary>Last block (tests, debug): the blow's speed into the guard and what was left of it (m/s; negative: it bounced back).</summary>
    public (float In, float Out) LastBlockSpeeds { get; private set; }
    /// <summary>Speed share (|k|) within which a blocked blow is simply stopped on the guard.</summary>
    public float BlockStopBand = 0.12f;
    /// <summary>How much more a shin holds than a forearm.</summary>
    public float ShinHoldScale = 1.5f;
    /// <summary>Clashes so far (tests, debug).</summary>
    public int ClashCount { get; private set; }

    /// <summary>Last move picked (tests, debug): its name and whether it was chained from another.</summary>
    public (string Name, bool Chained) LastMove { get; private set; } = (string.Empty, false);

    /// <summary>A bind (see CombatActionSystem.Blocks): the socket on the guard and the push-off.</summary>
    private sealed class Bind
    {
        public Entity Defender;
        /// <summary>The guarding bone the socket rides on, and the guard rail's ends in its frame.</summary>
        public Entity Bone;
        public Vector3 A, B;
        /// <summary>Where along the rail the blow met it (0..1), and whether it slides on along it over the bind.</summary>
        public float T0;
        public bool Slide;
        /// <summary>The surface's normal at the socket (bone frame), and how far the striking point stands off it (m).</summary>
        public Vector3 Normal;
        public float Standoff;
        /// <summary>From the striking point to the striking hand (world, at the snap): a blade meets with its edge.</summary>
        public Vector3 HandOffset;
        /// <summary>A weapon's bind (else a limb's): the reactions differ.</summary>
        public bool Blade;
        /// <summary>The push-off: which way, out to which side (world), world up, and the middle of the fight.</summary>
        public BindDeflect Deflect;
        public Vector3 Side, Up, Pivot;
        /// <summary>The striking point held at the snap, and where the defender's blocking limb met it then (world).</summary>
        public Vector3 HeldStart, DefendBase;
    }

    private readonly Dictionary<Entity, Bind> _binds = new();

    // =========================================================================================================
    // Picking moves
    // =========================================================================================================

    /// <summary>
    /// The best move among <paramref name="candidates"/> for a press: a move whose range window holds the opponent wins
    /// whatever the button; otherwise the button must match and the direction must match (exact or side beats any).
    /// In a pose graph, strikes that fit the press equally well are told apart by where they land
    /// (<paramref name="want"/>, high, middle or low on the opponent): the best fit of that band, else of the next band in
    /// <see cref="TargetBands.FallbackOrder"/> (a middle strike falls back to a high one, then a low one), the best fit
    /// being the one whose posed blow ends nearest its vital spot on the opponent (<see cref="StrikeMisfit"/>).
    /// Returns -1 when none fits.
    /// </summary>
    public int PickMove(Entity e, CombatWeaponPrototype w, IEnumerable<int> candidates, MoveInput input, MoveDirection dir, AttackHeight want = AttackHeight.Mid)
    {
        _tied.Clear();
        float dist = -1f;
        int best = -1;
        float bestScore = float.MinValue;
        // Someone lying on the floor in front: any press is a kick at them (fists don't reach the floor).
        float downDist = NearestOpponent(e, out Entity nearest);
        bool down = nearest != Entity.Null && IsDown(nearest) && downDist <= DownKickRange;
        foreach (int i in candidates)
        {
            if (i < 0 || i >= w.Moves.Count) continue;
            var m = w.Moves[i];
            float score;
            if (down && m.Limb is AttackLimb.FootL or AttackLimb.FootR) { score = 20f; goto scored; }
            if (m.HasRange)
            {
                if (dist < 0f) dist = NearestOpponent(e, out _);
                if (dist >= m.MinRange && dist <= m.MaxRange) { score = 10f; goto scored; }
            }
            if (w.InputOf(m) != input) continue;
            if (m.Direction == MoveDirection.Any) score = 1f;
            else if (m.Direction == dir || (m.Direction == MoveDirection.Side && dir is MoveDirection.Left or MoveDirection.Right)) score = 3f;
            else continue;
            // A range move out of its window is only a fallback.
            if (m.HasRange) score -= 0.5f;
            scored:
            if (score > bestScore) { bestScore = score; best = i; _tied.Clear(); }
            if (score == bestScore) _tied.Add(i);
        }
        if (best < 0 || !w.IsPoseGraph || _tied.Count < 2) return best;
        // Tied for the press: the best fit for the band wanted.
        Entity target = nearest;
        int pick = TargetBands.PickBest(_tied,
            i => StrikeOf(w, w.Moves[i]) is { } s ? StrikeBand(s) : AttackHeight.Mid,
            i => StrikeOf(w, w.Moves[i]) is { } s ? StrikeMisfit(e, s, target) : float.MaxValue,
            want, out var band);
        if (pick < 0) return best;
        int chosen = _tied[pick];
        var strike = StrikeOf(w, w.Moves[chosen]);
        LastStrikePick = (w.Moves[chosen].Name, want, band, strike != null ? StrikeMisfit(e, strike, target) : 0f, _tied.Count);
        return chosen;
    }

    private readonly List<int> _tied = new();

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

    private void StartMove(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, int index, bool chained)
    {
        ClearContact(e);
        a.QueuedStart = false;
        a.Blocking = false;
        a.ComboIndex = index;
        a.HeavyAttack = false;
        a.Countering = false;
        a.AimOverride = null;
        a.ChainQueued = a.ThrowQueued = false;
        a.ChainCount = chained ? a.ChainCount + 1 : 1;
        a.StrikeRate = 1f;
        a.AimWeight = 0f; a.AimOffset = Vector3.Zero; a.AimBone = null; a.AimLocked = false;
        var atk = w.Moves[index];
        LastMove = (atk.Name, chained);
        float d = NearestOpponent(e, out var target);
        a.StrikeTarget = target;
        // A move for range (the kick) steps in over its strike to land at the distance its limb reaches (at a body lying on
        // the floor, a little closer: the kick comes down onto it).
        float contact = target != Entity.Null && IsDown(target) ? DownContactDistance : RangedContactDistance;
        a.LungeExtra = atk.HasRange && target != Entity.Null ? Math.Clamp(d - contact - atk.Lunge, 0f, 0.8f) : 0f;
        // A kick closes the gap with a shuffle: a hop forward on the standing leg while the kicking leg comes up (over the
        // windup), not a dash during the strike. Most of the lunge moves into it; what is left goes with the strike.
        a.Shuffle = a.ShuffleDone = 0f;
        if (atk.Limb is AttackLimb.FootL or AttackLimb.FootR && atk.Kind == MoveKind.Strike)
        {
            a.Shuffle = MathF.Min(KickMaxShuffle, a.LungeExtra + atk.Lunge * KickShuffleShare);
            a.LungeExtra = -atk.Lunge * KickShuffleShare;
        }
        LastUnarmedChoice = (target == Entity.Null ? -1f : d, atk.Limb is AttackLimb.FootL or AttackLimb.FootR);
        SquareUp(e, target);
        Enter(ref a, CombatActionState.Windup, AttackChain.Timing(atk).Windup);
        if (atk.Kind == MoveKind.Strike) SendAttackSignal(e, a, w, index, target, d);
    }

    /// <summary>Last attack signal sent (tests, debug): attacker, target, the move and its time to impact (s).</summary>
    public (Entity From, Entity To, string Move, float Eta) LastSignal { get; private set; }

    /// <summary>
    /// The attack signal: the move goes out at an opponent it can reach (by the estimated distance), and the opponent is
    /// told who, with what, and how long until it lands (the windup and most of the strike, where it meets the body, at the attacker's agility). The
    /// defender's auto-defence then decides whether its arm or leg can get there in time (see StepDefense).
    /// </summary>
    private void SendAttackSignal(Entity e, in CombatActionComponent a, CombatWeaponPrototype w, int index, Entity target, float distance)
    {
        if (target == Entity.Null || !SkeletonHierarchy.IsAlive(target) || !target.Has<CombatActionComponent>()) return;
        var atk = w.Moves[index];
        float reach = MathF.Max(atk.HasRange ? atk.MaxRange : 0f, w.Reach + 0.25f) + atk.Lunge + a.LungeExtra + a.Shuffle + 0.3f;
        if (distance > reach) return;
        var timing = AttackChain.Timing(atk);
        float eta = (timing.Windup + timing.Active * 0.75f) / MathF.Max(0.1f, a.Speed);
        ref var d = ref target.Get<CombatActionComponent>();
        d.SignalFrom = e;
        d.SignalMove = index;
        d.SignalEta = eta;
        d.SignalAge = 0f;
        LastSignal = (e, target, atk.Name, eta);
    }

    /// <summary>Longest kick shuffle (m), and the share of the kick's own lunge that goes into it.</summary>
    public float KickMaxShuffle = 0.6f;
    public float KickShuffleShare = 0.6f;
    /// <summary>How high (m) the hips rise in the kick's shuffle-hop.</summary>
    public float KickHopHeight = 0.045f;

    /// <summary>
    /// The kick's shuffle, one frame of the windup: the body steps in along the facing by the share of
    /// <see cref="CombatActionComponent.Shuffle"/> the windup has eased through (slow out, quick through the middle, slow
    /// in), so it hops in as the leg chambers instead of dashing in during the strike.
    /// </summary>
    private void StepShuffle(Entity e, ref CombatActionComponent a)
    {
        if (a.Shuffle <= 0f || a.State != CombatActionState.Windup) return;
        float t = a.StateLength > 1e-4f ? Math.Clamp(a.StateTime / a.StateLength, 0f, 1f) : 1f;
        float want = a.Shuffle * t * t * (3f - 2f * t);
        float step = want - a.ShuffleDone;
        if (step <= 0f) return;
        a.ShuffleDone = want;
        Lunge(e, step);
    }

    /// <summary>Hip lift (m) of a kick's shuffle-hop now: a single arc over the windup.</summary>
    public float HopLift(in CombatActionComponent a)
    {
        if (a.Shuffle <= 0.02f || a.State != CombatActionState.Windup) return 0f;
        float t = a.StateLength > 1e-4f ? Math.Clamp(a.StateTime / a.StateLength, 0f, 1f) : 1f;
        return KickHopHeight * MathF.Min(1f, a.Shuffle / 0.3f) * MathF.Sin(MathF.PI * t);
    }

    /// <summary>Centre-to-centre distance (m) at which a kick lands with the leg out (its lunge makes up the rest).</summary>
    public float RangedContactDistance = 1.1f;
    /// <summary>The same for a kick down at a body lying on the floor (to its pelvis).</summary>
    public float DownContactDistance = 0.65f;
    /// <summary>A body lying this close (m) in front turns any press into a kick at it.</summary>
    public float DownKickRange = 2.4f;

    private static void EndMoves(ref CombatActionComponent a)
    {
        a.QueuedStart = false;
        a.State = CombatActionState.Idle;
        a.ComboIndex = 0;
        a.HeavyAttack = false;
        a.ChainQueued = a.ThrowQueued = false;
    }

    /// <summary>Turns to face <paramref name="target"/> (the strike goes along the facing).</summary>
    private static void SquareUp(Entity e, Entity target)
    {
        if (target == Entity.Null || !e.Has<Asswipe.Shared.Components.Movement.CombatMovementComponent>()) return;
        var me = e.Get<TransformComponent>().Position;
        var them = target.Get<TransformComponent>().Position;
        ref var move = ref e.Get<Asswipe.Shared.Components.Movement.CombatMovementComponent>();
        Vector3 up = Up(e.Get<TransformComponent>());
        Vector3 to = (them - me).ToFloat();
        to -= up * Vector3.Dot(to, up);
        if (to.LengthSquared() < 1e-4f) return;
        move.Yaw = Asswipe.Shared.Movement.CombatMovementSystem.YawOf(up, to);
        ref var t = ref e.Get<TransformComponent>();
        t.Rotation = Asswipe.Shared.Movement.CombatMovementSystem.Orientation(up, move.Yaw);
    }

    /// <summary>The move-map part of <see cref="Step"/>. True when it handled the state this frame.</summary>
    private bool StepMoves(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, in CombatActionIntent intent)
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
                if (a.ChainQueued && !a.QueuedStart && a.StateTime >= LinkPoint * a.StateLength)
                {
                    int next = PickMove(e, w, Links(w, a.ComboIndex, e).ToList(), a.QueuedInput, a.QueuedDirection);
                    if (next >= 0) { StartMove(e, ref a, w, next, chained: true); return true; }
                    a.QueuedStart = true;
                }
                if (a.StateTime >= a.StateLength)
                {
                    bool queued = a.ChainQueued;
                    var qi = a.QueuedInput; var qd = a.QueuedDirection;
                    EndMoves(ref a);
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

    // =========================================================================================================
    // Bind state
    // =========================================================================================================

    private void StepBound(Entity e, ref CombatActionComponent a, CombatWeaponPrototype? weapon)
    {
        if (a.StateTime < a.StateLength) return;
        if (a.BindAttacker)
        {
            var atk = CurrentAttack(weapon, a);
            FinishDeflect(e, weapon, atk);
            _binds.Remove(e);
            a.BindAttacker = false;
            a.BindWith = Entity.Null;
            Enter(ref a, CombatActionState.Recovery, atk != null ? AttackChain.Timing(atk).Recovery : 0.2f);
            a.ChainQueued = false;
        }
        else
        {
            a.BindWith = Entity.Null;
            a.State = CombatActionState.Idle;
        }
    }

    /// <summary>Where a bound attacker's striking hand (or foot) is held (world): its striking point on the guard's socket,
    /// pushed off by the block as the bind runs. False when it is not bound.</summary>
    public bool TryBindPoint(Entity attacker, out Vector3D<double> point)
    {
        point = default;
        if (!_binds.TryGetValue(attacker, out var b) || !SkeletonHierarchy.IsAlive(b.Bone) || !attacker.Has<CombatActionComponent>()) return false;
        ref var a = ref attacker.Get<CombatActionComponent>();
        if (a.State != CombatActionState.Bound || !a.BindAttacker) return false;
        if (!BindStrikePoint(b, BindProgress(a), out var at, out _)) return false;
        point = (at + b.HandOffset).ToDouble();
        return true;
    }

    /// <summary>Where a bound attacker's striking point is (world), and the socket's normal, without the hand's offset
    /// (tests, debug).</summary>
    public bool TryBindStrikePoint(Entity attacker, out Vector3 point, out Vector3 normal)
    {
        point = normal = default;
        if (!_binds.TryGetValue(attacker, out var b) || !attacker.Has<CombatActionComponent>()) return false;
        ref readonly var a = ref attacker.Get<CombatActionComponent>();
        if (a.State != CombatActionState.Bound || !a.BindAttacker) return false;
        float progress = BindProgress(a);
        return SocketNow(b, progress, out _, out normal) && BindStrikePoint(b, progress, out point, out _);
    }

    private static void RailWorld(Entity bone, GuardRail rail, out Vector3D<double> start, out Vector3 along)
    {
        var world = SkeletonHierarchy.ComputeWorldMatrix(bone);
        var rot = BoneColliderMath.ExtractRotation(world);
        start = world.GetTranslation() + Vector3.Transform(rail.Offset, rot).ToDouble();
        along = Vector3.Transform(rail.Vector, rot);
    }

    // =========================================================================================================
    // Clash
    // =========================================================================================================

    private readonly Dictionary<string, Entity> _clashBones = new(StringComparer.Ordinal);

    /// <summary>
    /// An unarmed blow meeting a guard that is up. Returns false when the guard does not cover it (the hit lands as
    /// usual); true when the clash settled it.
    /// </summary>
    /// <summary>How far up (0..1) a blocking forearm or shin must be to take a blow that meets it on its way.</summary>
    public float BlockMeetRaise = 0.1f;

    private bool TryClash(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, AttackDefinition atk, in CharacterRayHit hit,
        DamageInput input, Vector3D<double> tip)
    {
        Entity target = hit.Target;
        if (!target.Has<CombatActionComponent>()) return false;
        var defender = _damage.DefenderOf(target, out var guard, hit.Point.ToFloat());
        if (guard == null) return false;
        var outcome = DefenseRules.Resolve(defender, input, hit.Collider.Zone, out _);
        // Bare-handed, the arms are the guard: a blow that meets a guarding arm from the front is on the guard even when it
        // lands outside the guard zone's box (the fists cover the face, above the mid zone).
        bool onArm = IsArm(hit.Bone);
        bool frontal = Vector3.Dot(-input.Direction, defender.Facing) > MathF.Cos(guard.GuardArcDegrees * 0.5f * MathF.PI / 180f);
        // The raised forearms also cover what is right behind them (head, neck, upper chest): a fist (thin, unlike the old
        // wide sweep) can reach those past the arms' colliders, but not past a real guard.
        bool behindArms = hit.Bone is "head" or "neck" or "chest";
        if (outcome == DefenseOutcome.None && defender.Blocking && (onArm || behindArms) && frontal) outcome = DefenseOutcome.Blocked;
        // A kick checked by the raised shin (the auto-defence's check) is on the guard too.
        ref readonly var ta = ref target.Get<CombatActionComponent>();
        // The procedural block meets the blow out in front, often before the limb has finished coming up: a forearm (or
        // shin) already on its way into the blow's line takes it as a block once it is part way there.
        // Mid-move (its own blow going out), a fighter isn't guarding, but a free limb sent out by the procedural block
        // meets the blow once it is part way there: only that limb, on its own side.
        bool midMove = ta.State is CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery;
        bool limbOut = midMove && DefenseBlocks(ta) && ta.DefendWeight >= BlockMeetRaise
                       && IsLeftBone(hit.Bone) == ta.DefendSide > 0f;
        bool meeting = (ta.Blocking && ta.GuardRaise >= BlockMeetRaise) || limbOut;
        bool checkedLeg = ta.Defense == AutoDefense.Check && meeting && IsLeg(hit.Bone);
        bool intercepted = ta.Defense == AutoDefense.Intercept && meeting && onArm && frontal;
        if (outcome == DefenseOutcome.None && (checkedLeg || intercepted)) outcome = DefenseOutcome.Blocked;
        if (outcome is not (DefenseOutcome.Blocked or DefenseOutcome.Parried or DefenseOutcome.GuardBroken)) return false;

        Vector3 dir = input.Direction;

        SkeletonHierarchy.BuildBoneNameMap(target, _clashBones);
        // The guarding arm nearest the blow.
        Entity arm = Entity.Null;
        string armName = string.Empty;
        double nearest = double.MaxValue;
        foreach (var name in new[] { "forearm.L", "forearm.R" })
        {
            if (!_clashBones.TryGetValue(name, out var b) || !SkeletonHierarchy.IsAlive(b)) continue;
            double d = (SkeletonHierarchy.ComputeWorldMatrix(b).GetTranslation() - hit.Point).Length;
            if (d < nearest) { nearest = d; arm = b; armName = name; }
        }

        // Strength against strength, each limb as strong as its condition and the pain leave it (a hurt arm guards and
        // strikes weaker on its side). A shin holds half again what a forearm does.
        float attack = AttributesComponent.StrengthOf(e) * atk.Power * LimbConditionComponent.StrengthOf(e, LimbOf(atk.Limb))
                       * (a.HeavyAttack ? HeavyPowerScale : 1f);
        Limb holdLimb = checkedLeg ? (IsLeftBone(hit.Bone) ? Limb.LegL : Limb.LegR) : (armName.EndsWith(".L", StringComparison.Ordinal) ? Limb.ArmL : Limb.ArmR);
        float hold = AttributesComponent.StrengthOf(target) * MathF.Max(0.01f, guard.GuardPower) * LimbConditionComponent.StrengthOf(target, holdLimb)
                     * (checkedLeg ? ShinHoldScale : 1f);
        float ratio = attack / MathF.Max(1e-3f, hold);

        // The block slows the blow by the two strengths: what is left of its speed is v·(r − 1)/(r + 1) for a strength ratio
        // r. Equal strengths stop it dead; a stronger attacker drives on through, slowed; a stronger defender knocks it back,
        // and always slower than it came in (|r − 1|/(r + 1) < 1).
        float vIn = MathF.Max(0.5f, input.VelocityMps);
        float k = (ratio - 1f) / (ratio + 1f);
        float vOut = vIn * k;
        LastBlockSpeeds = (vIn, vOut);
        float strikeMass = StrikeMass(e, atk, out _);

        if (k > BlockStopBand)
        {
            // Through the guard, slowed: the blocking limb takes part of it, what is left carries on into the body behind.
            LastClash = (ClashOutcome.FollowThrough, ratio, hit.Point);
            var through = input;
            through.IgnoreGuard = true;
            through.VelocityMps = MathF.Max(0.5f, vOut);
            if (arm != Entity.Null && !checkedLeg)
            {
                var armPoint = SkeletonHierarchy.ComputeWorldMatrix(arm).GetTranslation();
                var from = armPoint - (dir * 0.45f).ToDouble();
                if (_damage.Raycast(from, dir, 0.7f, out var armHit, e, 0.06f) && armHit.Target == target)
                {
                    var armBlow = through;
                    armBlow.BaseDamage *= 0.5f * (1f - k);
                    _damage.ApplyHit(armHit, armBlow, e);
                }
            }
            // Energy goes with the square of the speed that is left.
            var onBody = through;
            onBody.BaseDamage *= k * k;
            onBody.MassKg *= k;
            // The strike itself runs on slower from here.
            a.StrikeRate = MathF.Max(0.2f, k);
            if (PhysicalStrikes) PushGuard(target, checkedLeg ? string.Empty : armName, dir, strikeMass * (vIn - vOut), hit.Point);
            if (k > 0.5f) Stagger(target, k, 0f);
            var start = hit.Point - (dir * 0.25f).ToDouble();
            if (_damage.Raycast(start, dir, 1.0f, out var bodyHit, e, 0.1f, IsBody) && bodyHit.Target == target)
                _damage.ApplyHit(bodyHit, onBody, e);
            else if (!IsArm(hit.Bone) && !(checkedLeg && IsLeg(hit.Bone)))
                _damage.ApplyHit(hit, onBody, e);
            return true;
        }

        if (k < -BlockStopBand)
        {
            // Knocked back: the striking limb rebounds at |vOut| (less than it came in with) and the attacker loses its turn
            // for longer the harder it bounced.
            LastClash = (ClashOutcome.Bounce, ratio, hit.Point);
            float back = -vOut;
            if (arm != Entity.Null && !checkedLeg)
                _reactions.React(new CharacterHitEvent(target, armName, hit.Point, dir, strikeMass * vIn * 0.15f, 0f, HitFlags.Blocked));
            Stagger(e, 0.35f + 0.65f * (-k), 0f);
            BlockedBy(e, target, checkedLeg ? hit.Bone : armName, 0f);
            // The rebound: the striking chain goes physical for a moment, thrown back along the blow at the rebound speed.
            if (PhysicalStrikes) DeflectStrike(e, atk, dir, strikeMass * back / MathF.Max(1e-3f, DeflectShare), hit.Point);
            // The guard took the stop and the throw-back: the defender's balance gets the momentum difference, which is less
            // than the blow's (it was the stronger).
            _balance.Push(target, dir * (strikeMass * (vIn - back) * 0.2f / MathF.Max(20f, MassOf(target))));
            return true;
        }

        // Bind: the blow is held on the guard's rail.
        GuardRail? railDef = null;
        Entity railBone = Entity.Null;
        float bestT = 0f;
        double bestGap = double.MaxValue;
        foreach (var rail in guard.GuardRails)
        {
            if (!_clashBones.TryGetValue(rail.Bone, out var b) || !SkeletonHierarchy.IsAlive(b)) continue;
            RailWorld(b, rail, out var start, out var along);
            float len2 = along.LengthSquared();
            float t = len2 > 1e-8f ? Math.Clamp(Vector3.Dot((tip - start).ToFloat(), along) / len2, 0f, 1f) : 0f;
            double gap = (start + (along * t).ToDouble() - tip).Length;
            if (gap < bestGap) { bestGap = gap; railDef = rail; railBone = b; bestT = t; }
        }
        if (railDef == null)
        {
            // No rails: hold at the arm.
            railDef = new GuardRail { Bone = armName, Vector = Vector3.Zero };
            railBone = arm;
            bestT = 0f;
        }
        if (railBone == Entity.Null) { Stagger(e, 0.4f, 0f); LastClash = (ClashOutcome.Bounce, ratio, hit.Point); return true; }

        LastClash = (ClashOutcome.Bind, ratio, hit.Point);
        // The fist (or foot) snaps to the socket on the guarding limb's rail and is held there.
        var bind = new Bind { Defender = target, Slide = railDef.Slide };
        Vector3 railA, railB;
        if (railDef.Vector.LengthSquared() > 1e-8f)
        {
            RailWorld(railBone, railDef, out var railStart, out var railAlong);
            railA = railStart.ToFloat();
            railB = railA + railAlong;
        }
        else railA = railB = SkeletonHierarchy.ComputeWorldMatrix(railBone).GetTranslation().ToFloat();
        PlaceSocket(bind, e, atk, railBone, railA, railB, tip.ToFloat(), dir, LimbBindStandoff);
        Bound(e, ref a, atk, target, bind, railDef.Bone.Length > 0 ? railDef.Bone : armName, input);
        // A fist bound on an arm jars it.
        if (arm != Entity.Null)
            _reactions.React(new CharacterHitEvent(target, armName, hit.Point, dir, input.Momentum * 0.25f, 0f, HitFlags.Blocked));
        // The guard takes the blow's weight: the defender is pushed back on its feet.
        _balance.Push(target, dir * (input.Momentum * 0.45f / MathF.Max(20f, MassOf(target))));
        _lastClash = (ClashOutcome.Bind, ratio, _lastClash.Item3);
        return true;
    }

    private static bool IsLeftBone(string bone) => bone.EndsWith(".L", StringComparison.Ordinal);

    private static bool IsArm(string bone) => bone.Contains("arm", StringComparison.Ordinal) || bone.StartsWith("hand", StringComparison.Ordinal)
        || bone.StartsWith("finger", StringComparison.Ordinal) || bone.StartsWith("thumb", StringComparison.Ordinal);
    private static bool IsLeg(string bone) => bone.StartsWith("shin", StringComparison.Ordinal) || bone.StartsWith("thigh", StringComparison.Ordinal)
        || bone.StartsWith("foot", StringComparison.Ordinal);
    private static bool IsBody(string bone) => !IsArm(bone) && !bone.StartsWith("shoulder", StringComparison.Ordinal);

    private static void Weights(in CombatActionComponent a, out float strike)
    {
        Asswipe.Client.Systems.Animation.AttackAnimationSystem.Weights(a, out _, out strike, out _);
    }

    private static string EffectorBone(AttackLimb limb) => Asswipe.Client.Systems.Animation.AttackAnimationSystem.EffectorBone(limb);
}

public enum ClashOutcome : byte
{
    None = 0,
    FollowThrough,
    Bounce,
    Bind,
}
