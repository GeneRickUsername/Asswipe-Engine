using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Automatic defence (strike contact lives in StrikeContactSystem).
///
/// <para><b>Procedural block</b> (<see cref="CombatActionComponent.AutoDefend"/>, and always while <see cref="CombatActionIntent.Block"/> is set: AI, console). A character
/// that is not attacking and sees a blow coming (an opponent in front, within that move's reach, winding up or striking at
/// it) reacts after <see cref="CombatActionComponent.DefendReaction"/> (at its agility): it works out where the blow will
/// land and sticks the limb on that side out into its line, the forearm against a high blow
/// (<see cref="AutoDefense.Intercept"/>) and the shin against a low one (<see cref="AutoDefense.Check"/>). The guard comes
/// up with it and counts once it is up; the limbs meet forearm on forearm, shin on shin, shin on forearm. There is no
/// dodging: what happens next is strength against strength (see ParrySystem). A press of attack cancels it into a counter.
/// Tuned by the defender's <see cref="DefenseConfigComponent"/>.</para>
/// </summary>
public sealed class DefenseSystem : EntitySystem
{
    [Dependency] private CombatPostureSystem _posture = default!;
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private WeaponReachSystem _reach = default!;
    [Dependency] private BlockSystem _blocks = default!;
    [Dependency] private DefensePointSystem _points = default!;

    public static DefenseConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<DefenseConfigComponent>() ? e.Get<DefenseConfigComponent>() : new DefenseConfigComponent();

    private readonly record struct ActiveAttacker(
        Entity Entity,
        Vector3D<double> Position,
        Vector3 Facing,
        AttackDefinition Move,
        CombatWeaponPrototype Weapon,
        float Reach,
        float TimeLeft);

    private readonly List<ActiveAttacker> _activeAttackers = new();
    private const double AttackerCellSize = 4.0;
    private readonly Dictionary<(long, long, long), List<int>> _attackerGrid = new();
    private readonly List<List<int>> _usedBuckets = new();
    private readonly Stack<List<int>> _bucketPool = new();

    private static (long, long, long) AttackerCell(in Vector3D<double> p) =>
        ((long)Math.Floor(p.X / AttackerCellSize), (long)Math.Floor(p.Y / AttackerCellSize), (long)Math.Floor(p.Z / AttackerCellSize));

    /// <summary>Last auto-defence picked (tests, debug): what, and against whom.</summary>
    public (AutoDefense Defense, Entity From) LastDefense { get; private set; }

    /// <summary>Last block decision (tests, debug): could it block, (unused: no evasions), seconds left, seconds the block needs.</summary>
    public (bool CanBlock, bool CanEvade, float Remaining, float BlockTime) LastBlockDecision { get; private set; }

    /// <summary>Last blocking limb picked (tests, debug): low (a leg) or high (an arm), its side (+1 left), and the busy limbs then.</summary>
    public (bool Low, float Side, int Busy) LastBlockLimb { get; private set; }

    /// <summary>Pre-filters the frame's active attackers once per frame instead of scanning all N combatants per defender.</summary>
    public void SetFrameEntities(IReadOnlyList<Entity> entities)
    {
        _points.BeginFrame();
        _activeAttackers.Clear();
        for (int i = 0; i < _usedBuckets.Count; i++) { _usedBuckets[i].Clear(); _bucketPool.Push(_usedBuckets[i]); }
        _usedBuckets.Clear();
        _attackerGrid.Clear();
        for (int i = 0; i < entities.Count; i++)
        {
            var o = entities[i];
            if (!SkeletonHierarchy.IsAlive(o) || !o.Has<CombatActionComponent>() || !o.Has<TransformComponent>()) continue;
            ref readonly var oa = ref o.Get<CombatActionComponent>();
            if (oa.State is not (CombatActionState.Windup or CombatActionState.Active)) continue;
            if (_posture.Disabled(o)) continue;
            var w = _weaponry.CurrentWeapon(o);
            var atk = CombatRules.CurrentAttack(o, w, oa);
            if (w == null || atk == null || (w.IsRanged && !w.IsPoseGraph)) continue;
            var ot = o.Get<TransformComponent>();
            float reach = CombatRules.ReachOf(CombatWeaponrySystem.Config(o), _reach.CombatReach(o, w), atk);
            float left = oa.State == CombatActionState.Windup ? (oa.StateLength - oa.StateTime) / MathF.Max(Config(o).MinRate, oa.Speed) : 0f;
            int idx = _activeAttackers.Count;
            _activeAttackers.Add(new ActiveAttacker(o, ot.Position, CombatRules.Facing(ot), atk, w, reach, left));
            var cell = AttackerCell(ot.Position);
            if (!_attackerGrid.TryGetValue(cell, out var bucket))
            {
                bucket = _bucketPool.Count > 0 ? _bucketPool.Pop() : new List<int>(4);
                _attackerGrid[cell] = bucket;
                _usedBuckets.Add(bucket);
            }
            bucket.Add(idx);
        }
    }

    /// <summary>The blow coming at <paramref name="e"/> soonest: the attacker, its move and where the limb comes from.</summary>
    private bool IncomingBlow(Entity e, out Entity attacker, out AttackDefinition? move, out CombatWeaponPrototype? weapon, out float timeLeft)
    {
        attacker = Entity.Null; move = null; weapon = null; timeLeft = 0f;
        if (_activeAttackers.Count == 0) return false;
        var me = e.Get<TransformComponent>();
        Vector3 up = CombatRules.Up(me);
        float cosArc = MathF.Cos(Config(e).IncomingArcDegrees * MathF.PI / 180f);
        float bestTime = float.MaxValue;
        if (_activeAttackers.Count <= 12)
        {
            for (int i = 0; i < _activeAttackers.Count; i++)
            {
                var o = _activeAttackers[i];
                if (o.Entity == e) continue;
                Vector3 to = (me.Position - o.Position).ToFloat();
                to -= up * Vector3.Dot(to, up);
                float d2 = to.LengthSquared();
                if (d2 < 1e-6f || d2 > o.Reach * o.Reach) continue;
                float d = MathF.Sqrt(d2);
                if (Vector3.Dot(to / d, o.Facing) < cosArc) continue;
                if (o.TimeLeft < bestTime) { bestTime = o.TimeLeft; attacker = o.Entity; move = o.Move; weapon = o.Weapon; }
            }
            timeLeft = bestTime;
            return attacker != Entity.Null;
        }
        var (cx, cy, cz) = AttackerCell(me.Position);
        for (long dx = -1; dx <= 1; dx++)
        for (long dy = -1; dy <= 1; dy++)
        for (long dz = -1; dz <= 1; dz++)
        {
            if (!_attackerGrid.TryGetValue((cx + dx, cy + dy, cz + dz), out var bucket)) continue;
            for (int bi = 0; bi < bucket.Count; bi++)
            {
                var o = _activeAttackers[bucket[bi]];
                if (o.Entity == e) continue;
                Vector3 to = (me.Position - o.Position).ToFloat();
                to -= up * Vector3.Dot(to, up);
                float d2 = to.LengthSquared();
                if (d2 < 1e-6f || d2 > o.Reach * o.Reach) continue;
                float d = MathF.Sqrt(d2);
                if (Vector3.Dot(to / d, o.Facing) < cosArc) continue;
                if (o.TimeLeft < bestTime) { bestTime = o.TimeLeft; attacker = o.Entity; move = o.Move; weapon = o.Weapon; }
            }
        }
        timeLeft = bestTime;
        return attacker != Entity.Null;
    }

    /// <summary>
    /// The procedural block. A fighter that sees a blow coming (or that is told to block) asks where it will land: a
    /// blow above BlockConfig.LegBlockHeight is met with the forearm on that side (<see cref="AutoDefense.Intercept"/>),
    /// a lower one with the shin (<see cref="AutoDefense.Check"/>). The limb goes forward into the blow's line, about
    /// <see cref="DefenseConfigComponent.BlockReach"/> in front, so the two limbs meet forearm on forearm (or shin on shin, shin on forearm). It
    /// only counts if the limb can get there before the blow lands. No evasions: the body stays where it is.
    /// </summary>
    public void StepDefense(Entity e, ref CombatActionComponent a, float dt, float speed, bool free, bool manualBlock, int busy = 0)
    {
        var cfg = Config(e);
        // Locked in a bind: the guard holds, coming up to full over a moment (not snapping to it), its point following the bind.
        a.SignalAge += dt;
        if (a.SignalFrom != Entity.Null && a.SignalAge > a.SignalEta + cfg.BindGrace) a.SignalFrom = Entity.Null;
        Entity attacker = Entity.Null;
        AttackDefinition? atk = null;
        float timeLeft = 0f;
        bool threat = (a.AutoDefend || manualBlock) && IncomingBlow(e, out attacker, out atk, out _, out timeLeft);
        if (!threat || !free)
        {
            a.DefendTimer = -1f;
            if (!free || (a.Defense != AutoDefense.None && !threat)) ReleaseDefense(ref a, dt, speed, cfg);
            return;
        }

        // Where the blow will land: the striking limb at full strike, aimed at the vital spot it is after.
        var me = e.Get<TransformComponent>();
        var at = attacker.Get<TransformComponent>();
        Vector3 up = CombatRules.Up(me);
        Vector3 from = (at.Position - me.Position).ToFloat();
        Vector3 flat = from - up * Vector3.Dot(from, up);
        Vector3 toward = flat.LengthSquared() > 1e-6f ? -Vector3.Normalize(flat) : -CombatRules.Facing(me);
        Vector3 ahead = Vector3.Normalize(flat.LengthSquared() > 1e-6f ? flat : CombatRules.Facing(me));
        Vector3 myLeft = Vector3.Cross(up, CombatRules.Facing(me));
        var path = _points.PredictBlow(attacker, atk!, cfg);
        bool havePath = path.HavePath;
        var root = path.Root;
        var tip = path.Tip;
        Vector3 travelDir = path.TravelDir;
        // A style's technique says which height it strikes at; its limb may still be far from it in the windup.
        float tipHeight = !CombatRules.HasPoses(atk!) ? CombatRules.HeightOf(atk!.Height) : havePath ? Vector3.Dot((tip - me.Position).ToFloat(), up) : (CombatRules.IsKick(atk!) ? cfg.LowFallbackHeight : CombatRules.HeightOf(atk!.Height));
        bool low;

        if (a.Defense == AutoDefense.None || a.DefendFrom != attacker)
        {
            if (a.DefendTimer < 0f) a.DefendTimer = a.DefendReaction * (manualBlock ? cfg.ManualBlockReaction : 1f) / MathF.Max(cfg.MinRate, speed);
            a.DefendTimer -= dt;
            if (a.DefendTimer > 0f) { ReleaseDefense(ref a, dt, speed, cfg); return; }
            a.DefendTimer = -1f;
            a.DefendFrom = attacker;
            // Can the limb get there in time? The attack signal says how long until the blow lands; raising the forearm (or
            // the shin) into its path takes the guard's raise time at this fighter's agility, slower for a hurt limb.
            float remaining = a.SignalFrom == attacker ? a.SignalEta - a.SignalAge : timeLeft + cfg.ReactionSlack / MathF.Max(cfg.MinRate, speed);
            var guardWeapon = _weaponry.DefenderGuard(e);
            float baseRaise = guardWeapon is { GuardRaiseTime: > 0f } ? guardWeapon.GuardRaiseTime : cfg.FallbackGuardRaise;
            float raise = baseRaise / MathF.Max(cfg.MinRate, speed);
            float sideNow = BlowSide(attacker, atk!, me, at, up, myLeft, havePath, tip, cfg);
            // The block for where it lands: the weapon's block pose for that height (its limb and side), else a hand for a
            // high blow and a foot for a low one, whichever on that side is free, else the other side's.
            bool limbFree = _blocks.ChooseBlock(e, ref a, tipHeight, sideNow, busy, out low, out sideNow);
            LastBlockLimb = (low, sideNow, busy);
            Limb blockLimb = low ? (sideNow >= 0f ? Limb.LegL : Limb.LegR) : (sideNow >= 0f ? Limb.ArmL : Limb.ArmR);
            float limb = MathF.Max(cfg.MinLimbStrength, e.Has<LimbConditionComponent>()
                ? e.Get<LimbConditionComponent>().Function(blockLimb) : 1f);
            float lineScale = 1f;
            if (e.Has<CombatStyleComponent>())
            {
                var blockCfg = BlockSystem.Config(e);
                var incomingBand = BlockMath.BandOf(tipHeight, blockCfg.LegBlockHeight, blockCfg.HighBlockHeight);
                int match = CombatRules.GuardLineMatch(e.Get<CombatStyleComponent>().ActiveGuard, incomingBand);
                lineScale = match > 0 ? 0.68f : match < 0 ? 1.38f : 1f;
            }
            float blockTime = raise * lineScale * (low ? cfg.CheckRaiseScale : 1f) / limb * (manualBlock ? cfg.ManualBlockTimeShare : 1f);
            bool canBlock = limbFree && remaining >= blockTime;
            a.Defense = !canBlock ? AutoDefense.None : low ? AutoDefense.Check : AutoDefense.Intercept;
            LastBlockDecision = (canBlock, false, remaining, blockTime);
            LastDefense = (a.Defense, attacker);
            if (a.Defense == AutoDefense.None)
            {
                // Too late: it stands and takes it (the timer keeps it from trying again for this blow).
                a.DefendFrom = attacker;
                a.DefendTimer = cfg.LateBlockCooldown;
                return;
            }
        }
        // The height can change as the blow comes (a kick that rises): pick again while it is still early, if a limb is free.
        else if (a.DefendWeight < cfg.RepickWeight && _blocks.BlockNeedsRepick(e, a, tipHeight))
        {
            if (!_blocks.ChooseBlock(e, ref a, tipHeight, BlowSide(attacker, atk!, me, at, up, myLeft, havePath, tip, cfg), busy, out bool leg, out _))
            { ReleaseDefense(ref a, dt, speed, cfg); return; }
            a.Defense = leg ? AutoDefense.Check : AutoDefense.Intercept;
        }

        float side = BlowSide(attacker, atk!, me, at, up, myLeft, havePath, tip, cfg);
        // The limb that blocks may be the other side's when this side's is busy; and one that has become busy lets go. A
        // block pose keeps its own limb.
        if (_blocks.BlockNodeOf(e, a) is { } blockNode)
        {
            if (!_blocks.BlockLimbFree(e, a, busy)) { ReleaseDefense(ref a, dt, speed, cfg); return; }
            side = CombatRules.LeftLimb(CombatRules.PhysicalLimb(e, blockNode.Limb)) ? 1f : -1f;
        }
        else if (!BlockSystem.PickBlockLimb(a.Defense == AutoDefense.Check, side, busy, out side)) { ReleaseDefense(ref a, dt, speed, cfg); return; }
        low = a.Defense == AutoDefense.Check;
        // The meeting point: on the blow's line where it passes BlockReach in front of us (its limb from the shoulder or hip
        // out to the aimed fist or foot); without the line, in front of us at the blow's height on its side.
        float height = havePath ? tipHeight : (low ? cfg.LowFallbackHeight : CombatRules.HeightOf(atk!.Height) + cfg.StandingBlowLift);
        var attackerState = attacker.Get<CombatActionComponent>();
        float error = attackerState.WonAgainst(e) ? attackerState.GuardError : 0f;
        _points.Meet(e, ref a, cfg, me, up, ahead, myLeft, side, low, height, havePath, root, tip, travelDir, dt, error);
        a.DefendDirection = toward;
        a.DefendSide = side;
        // A parry is an intercept: the guarding limb or weapon goes in so it meets the blow on its way, not before. It holds
        // back (the stance's guard, weight 0) until the blow is InterceptLead from landing, then rises into its line, still
        // moving when they meet. One that was up and still when the blow came (a feint, a late swing) is only an early block.
        float untilLanding = a.SignalFrom == attacker ? a.SignalEta - a.SignalAge : timeLeft + cfg.ReactionSlack / MathF.Max(cfg.MinRate, speed);
        // The signal's time is the move's planned timing, sent before the graph sets its real (slower or faster) windup and
        // strike: read what is left from the attacker's own state instead.

        // A sword's blade is out past the hand: it meets the guard early in the strike, a fist later.
        float contactShare = _weaponry.CurrentWeapon(attacker) is { Kind: not WeaponKind.Unarmed } ? cfg.ActiveBladeContactShare : cfg.ActiveContactShare;
        if (attackerState.State == CombatActionState.Windup)
        {
            float activeLength = CombatRules.HasPoses(atk!) ? cfg.FallbackActiveLength : atk!.Active;
            if (_weaponry.CurrentWeapon(attacker) is { } aw && CombatRules.Node(aw, attackerState.PoseTo) is { } fromNode && CombatRules.Node(aw, attackerState.ComboIndex) is { } strikeNode)
                activeLength = CombatWeaponPrototype.EdgeTime(fromNode, strikeNode);
            float rate = MathF.Max(cfg.MinRate, attackerState.Speed);
            untilLanding = (attackerState.StateLength - attackerState.StateTime) / rate + contactShare * activeLength / rate;
        }
        // Once the blow is out: the blade reaches the meeting point about ActiveContactShare of the way through the strike (the
        // guard goes to a point along the swing, not its end), whatever the signal's planned timing said.
        if (attackerState.State == CombatActionState.Active)
            untilLanding = MathF.Max(0f, attackerState.StateLength * contactShare - attackerState.StateTime) / MathF.Max(cfg.MinRate, attackerState.Speed);
        float goIn = cfg.InterceptLead / MathF.Max(cfg.MinRate, speed);
        float want = untilLanding <= goIn || a.DefendWeight > cfg.InterceptRiseWeight ? 1f : 0f;
        // A guard already moving during windup can still commit to the wrong line.
        if (error > 0f)
        {
            float sinceContact = (attackerState.StateTime - attackerState.StateLength * contactShare) / MathF.Max(cfg.MinRate, attackerState.Speed);
            if (sinceContact < cfg.MissDelay * error) want = 0f;
            want *= 1f - error * error;
        }
        SpringDamper.Step(ref a.DefendWeight, ref a.DefendVelocity, want, cfg.DefendFrequency * speed, cfg.DefendDamping, dt);
        a.DefendWeight = Math.Clamp(a.DefendWeight, 0f, cfg.DefendWeightMax);
    }

    /// <summary>Which side of the defender (+1 its left, -1 its right) a blow comes in on: the side the striking limb swings
    /// from, seen from the defender, or where its aimed tip is when the path is known and clearly off centre.</summary>
    private static float BlowSide(Entity attacker, AttackDefinition atk, in TransformComponent me, in TransformComponent at, Vector3 up, Vector3 myLeft,
        bool havePath, Vector3D<double> tip, DefenseConfigComponent cfg)
    {
        Vector3 attackerLeft = Vector3.Cross(up, CombatRules.Facing(at));
        float limbSide = CombatRules.LeftLimb(CombatRules.PhysicalLimb(attacker, atk.Limb)) ? 1f : -1f;
        Vector3 limbRoot = (at.Position - me.Position).ToFloat() + attackerLeft * (cfg.BlowSideOffset * limbSide);
        float side = Vector3.Dot(limbRoot, myLeft);
        // A hook or a round kick comes round from its own side; a straight blow at an off-centre spot comes in on that side.
        // A style's technique has no aimed tip to read.
        if (havePath && CombatRules.HasPoses(atk) && atk.Direction != MoveDirection.Side)
        {
            float tipSide = Vector3.Dot((tip - me.Position).ToFloat(), myLeft);
            if (MathF.Abs(tipSide) > cfg.BlowSideDeadzone) side = tipSide;
        }
        return side >= 0f ? 1f : -1f;
    }

    private static void ReleaseDefense(ref CombatActionComponent a, float dt, float speed, DefenseConfigComponent cfg)
    {
        if (a.Defense == AutoDefense.None) { a.DefendWeight = 0f; a.DefendVelocity = 0f; a.BlockPose = -1; a.BlockPoseId = null; return; }
        SpringDamper.Step(ref a.DefendWeight, ref a.DefendVelocity, 0f, cfg.DefendFrequency * cfg.ReleaseFrequencyScale * speed, cfg.ReleaseDamping, dt);
        if (a.DefendWeight <= cfg.ReleaseStopWeight && MathF.Abs(a.DefendVelocity) < cfg.ReleaseStopVelocity)
        {
            a.Defense = AutoDefense.None;
            a.DefendFrom = Entity.Null;
            a.DefendWeight = a.DefendVelocity = 0f;
            a.BlockPose = -1; a.BlockPoseId = null;
        }
    }
}
