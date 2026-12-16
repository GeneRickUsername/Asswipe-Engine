using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Blocks and binds, one system for blades and limbs.
///
/// <para><b>Block poses.</b> A weapon's pose graph can hold <see cref="PoseStage.Block"/> nodes: each meets a blow at a
/// height (High, Mid or Low) with a limb (a hand, or a foot for a shin check), and says which way it pushes a bound blow
/// off (<see cref="AttackDefinition.Deflect"/>). When a blow comes in, the defence reads where it will land, takes its
/// band (<see cref="BindMath.BandOf"/>: under <see cref="LegBlockHeight"/> low, from <see cref="HighBlockHeight"/> high)
/// and picks a block for it the same way a strike is picked (TargetBands.PickRandom: the wanted band, else one band
/// away, else two, one of the fitting blocks drawn from the fighter's shared random so every client picks the same; the
/// blow's own side first). Blocks whose limb is busy are left out. A graph without blocks keeps the plain forearm-or-shin
/// choice.</para>
///
/// <para><b>Binds.</b> A blow that binds on a guard (a fist on a forearm, a blade on a blade) snaps to a socket on the
/// guarding surface: the nearest point of the guard's rail, facing out along the surface's normal
/// (<see cref="BindMath.Socket"/>). The striking hand is held there, off the surface by its thickness, and the socket
/// moves with the guarding limb. Over the bind the block then pushes the blow off its line the way the block says (aside,
/// up, down, or around both fighters), the guarding limb going with it. Fists and blades share all of it; only the
/// reactions differ: a fist bound on an arm jars the arm and, once pushed off, turns the attacker's body off line; a blade
/// rings off without a flinch, its arm is thrown off by the push and the defender gets longer to answer.</para>
/// </summary>
public sealed partial class CombatActionSystem
{
    /// <summary>Height (m above the feet) from which a blow is high (head) for picking a block; under
    /// <see cref="LegBlockHeight"/> it is low.</summary>
    public float HighBlockHeight = 1.4f;
    /// <summary>How far (m) a block pushes a bound blow off, and how far round (degrees) an Around block winds it.</summary>
    public float DeflectDistance = 0.3f;
    public float DeflectAngle = 50f;
    /// <summary>Thickness a bound fist stands off a forearm or shin (m): the limb's half-width.</summary>
    public float LimbBindStandoff = 0.045f;
    /// <summary>Unarmed: how hard (m/s) a blow pushed off the line turns the attacker's body with it.</summary>
    public float UnarmedDeflectPush = 0.6f;
    /// <summary>Blades: the push-off's throw on the striking arm (N·s), and how much longer the defender has to answer.</summary>
    public float BladeDeflectImpulse = 6f;
    public float BladeCounterBonus = 0.25f;

    /// <summary>Last block pose picked (tests, debug): the defender, the node, the band wanted and the band it came from.</summary>
    public (Entity Defender, string Node, AttackHeight Want, AttackHeight Used) LastBlockPick { get; private set; }
    /// <summary>Last bind (tests, debug): attacker, defender, whether it was a weapon's, the socket (world), its normal,
    /// the deflection, and where the striking point was held at the snap.</summary>
    public (Entity Attacker, Entity Defender, bool Blade, Vector3 Socket, Vector3 Normal, BindDeflect Deflect, Vector3 Held) LastBind { get; private set; }
    /// <summary>Binds so far (tests, debug).</summary>
    public int BindCount { get; private set; }
    /// <summary>Last push-off finished (tests, debug): attacker, the deflection, where the blow was held and where it ended.</summary>
    public (Entity Attacker, BindDeflect Deflect, Vector3 From, Vector3 To) LastDeflectEnd { get; private set; }

    // =========================================================================================================
    // Block poses
    // =========================================================================================================

    /// <summary>Busy-limb bit of a block's limb.</summary>
    private static int LimbBit(AttackLimb limb) => LegLimb(limb)
        ? (LeftLimb(limb) ? BusyLegL : BusyLegR)
        : (LeftLimb(limb) ? BusyArmL : BusyArmR);

    private readonly List<int> _blockScratch = new();

    /// <summary>
    /// The block in <paramref name="w"/>'s graph for a blow in band <paramref name="want"/> coming in on
    /// <paramref name="side"/> (+1 the defender's left), with the limbs in <paramref name="busy"/> unable to block. Picked
    /// the way strikes are (TargetBands.PickRandom): the wanted band, else one band away, else two, one of the fitting
    /// blocks drawn from the fighter's shared random. Blocks on the blow's side are taken first unless only the other side
    /// has one nearer the wanted band; a leg block never takes a high blow. -1 when no block is free.
    /// </summary>
    public int SelectBlock(CombatWeaponPrototype w, AttackHeight want, float side, int busy, ref SharedRandom random, out AttackHeight used)
    {
        _blockScratch.Clear();
        foreach (int i in w.BlockIndices())
        {
            var limb = w.PoseGraph[i].Limb;
            // A shin can't reach up to a blow at the head, whatever the fallback says.
            if ((busy & LimbBit(limb)) == 0 && !(want == AttackHeight.High && LegLimb(limb))) _blockScratch.Add(i);
        }
        bool left = side >= 0f;
        // Which band each side could give, without drawing yet.
        int bestSame = int.MaxValue, bestAny = int.MaxValue;
        foreach (int i in _blockScratch)
        {
            int steps = TargetBands.Steps(w.PoseGraph[i].Height, want);
            bestAny = Math.Min(bestAny, steps);
            if (LeftLimb(w.PoseGraph[i].Limb) == left) bestSame = Math.Min(bestSame, steps);
        }
        if (bestAny == int.MaxValue) { used = want; return -1; }
        bool sameSideOnly = bestSame == bestAny;
        int pick = TargetBands.PickRandom(_blockScratch, i => w.PoseGraph[i].Height,
            sameSideOnly ? i => LeftLimb(w.PoseGraph[i].Limb) == left : null, want, ref random, out used);
        return pick < 0 ? -1 : _blockScratch[pick];
    }

    /// <summary>
    /// Picks how to meet a blow landing <paramref name="height"/> m up on <paramref name="side"/>: the block pose from the
    /// weapon's graph (it sets the limb, its side and whether it is a leg), or without blocks in the graph the forearm or
    /// shin on that side. False when no limb is free.
    /// </summary>
    private bool ChooseBlock(Entity e, ref CombatActionComponent a, float height, float side, int busy, out bool leg, out float limbSide)
    {
        var w = CurrentWeapon(e);
        if (w != null && w.IsPoseGraph && w.HasBlocks)
        {
            var want = BindMath.BandOf(height, LegBlockHeight, HighBlockHeight);
            EnsureSeed(e, ref a);
            int pick = SelectBlock(w, want, side, busy, ref a.Random, out var used);
            if (pick < 0) { leg = false; limbSide = side; SetBlockPose(ref a, null, -1); return false; }
            var node = w.PoseGraph[pick];
            leg = LegLimb(node.Limb);
            limbSide = LeftLimb(node.Limb) ? 1f : -1f;
            SetBlockPose(ref a, node, pick);
            LastBlockPick = (e, node.Name, want, used);
            return true;
        }
        SetBlockPose(ref a, null, -1);
        leg = height < LegBlockHeight;
        return PickBlockLimb(leg, side, busy, out limbSide);
    }

    private static void SetBlockPose(ref CombatActionComponent a, AttackDefinition? node, int index)
    {
        a.BlockPose = index;
        a.BlockPoseId = node != null && node.Pose.IsValid ? node.Pose.Id : null;
    }

    /// <summary>The block pose a defender is in, if any.</summary>
    private AttackDefinition? BlockNodeOf(Entity e, in CombatActionComponent a)
    {
        if (a.BlockPose < 0) return null;
        var w = CurrentWeapon(e);
        return w != null && a.BlockPose < w.PoseGraph.Count && w.PoseGraph[a.BlockPose].Stage == PoseStage.Block ? w.PoseGraph[a.BlockPose] : null;
    }

    /// <summary>Whether the blow has moved out of what the current block meets: out of the block pose's band, or (without
    /// block poses) from a leg's height to an arm's or back.</summary>
    private bool BlockNeedsRepick(Entity e, in CombatActionComponent a, float height, bool low)
    {
        if (BlockNodeOf(e, a) is { } node)
        {
            var band = BindMath.BandOf(height, LegBlockHeight, HighBlockHeight);
            // Only when that band has a block of its own (else the pick falls back to the same one again).
            var w = CurrentWeapon(e);
            return node.Height != band && w != null && w.BlockIndices().Any(i => w.PoseGraph[i].Height == band);
        }
        return (a.Defense == AutoDefense.Check) != low;
    }

    /// <summary>Whether the limb of the block pose a defender is in is still free.</summary>
    private bool BlockLimbFree(Entity e, in CombatActionComponent a, int busy) =>
        BlockNodeOf(e, a) is not { } node || (busy & LimbBit(node.Limb)) == 0;

    // =========================================================================================================
    // Sockets
    // =========================================================================================================

    /// <summary>
    /// Fills in a bind's socket: the guard rail's ends in <paramref name="bone"/>'s frame, the point the blow met it and the
    /// surface's normal there (<see cref="BindMath.Socket"/>), how far the striking point stands off it, and where the
    /// attacker's striking hand sits from its striking point (a blade meets with its edge, not the hand).
    /// </summary>
    private void PlaceSocket(Bind b, Entity attacker, AttackDefinition atk, Entity bone, Vector3 railA, Vector3 railB, Vector3 strikePoint,
        Vector3 blowDirection, float standoff)
    {
        var world = SkeletonHierarchy.ComputeWorldMatrix(bone);
        var origin = world.GetTranslation();
        var inv = Quaternion.Inverse(BoneColliderMath.ExtractRotation(world));
        BindMath.Socket(railA, railB, strikePoint, blowDirection, out var point, out var normal, out float t);
        b.Bone = bone;
        b.A = Vector3.Transform(railA - origin.ToFloat(), inv);
        b.B = Vector3.Transform(railB - origin.ToFloat(), inv);
        b.T0 = t;
        b.Normal = Vector3.Transform(normal, inv);
        b.Standoff = standoff;
        b.HandOffset = Vector3.Zero;
        _socketBones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(attacker, _socketBones);
        if (_socketBones.TryGetValue(EffectorBone(atk.Limb), out var hand) && SkeletonHierarchy.IsAlive(hand))
            b.HandOffset = SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation().ToFloat() - strikePoint;
        // The hand stays within a blade's length of the socket.
        if (!float.IsFinite(b.HandOffset.X + b.HandOffset.Y + b.HandOffset.Z) || b.HandOffset.Length() > 1.4f) b.HandOffset = Vector3.Zero;
    }

    private readonly Dictionary<string, Entity> _socketBones = new(StringComparer.Ordinal);

    /// <summary>The socket now (world): the point on the rail (sliding along it over the bind for a sliding rail) and the
    /// surface's normal, which turn with the guarding limb.</summary>
    private static bool SocketNow(Bind b, float progress, out Vector3 point, out Vector3 normal)
    {
        point = normal = default;
        if (!SkeletonHierarchy.IsAlive(b.Bone)) return false;
        var world = SkeletonHierarchy.ComputeWorldMatrix(b.Bone);
        var rot = BoneColliderMath.ExtractRotation(world);
        float t = b.Slide ? b.T0 + (1f - b.T0) * progress * progress * (3f - 2f * progress) : b.T0;
        point = world.GetTranslation().ToFloat() + Vector3.Transform(b.A + (b.B - b.A) * t, rot);
        normal = Vector3.Transform(b.Normal, rot);
        if (normal.LengthSquared() > 1e-8f) normal = Vector3.Normalize(normal);
        return float.IsFinite(point.X + point.Y + point.Z);
    }

    /// <summary>
    /// Where the bound blow's striking point is at <paramref name="progress"/> (0..1 over the bind): on the socket, off the
    /// surface by its thickness, then pushed off by the block. <paramref name="held"/> is where it would be without the
    /// push.
    /// </summary>
    private bool BindStrikePoint(Bind b, float progress, out Vector3 point, out Vector3 held)
    {
        point = held = default;
        if (!SocketNow(b, progress, out var socket, out var normal)) return false;
        held = socket + normal * b.Standoff;
        float angle = DeflectAngle * MathF.PI / 180f;
        point = BindMath.Deflect(b.Deflect, held, b.Side, b.Up, b.Pivot, DeflectDistance, angle, progress);
        return float.IsFinite(point.X + point.Y + point.Z);
    }

    private static float BindProgress(in CombatActionComponent a) =>
        a.StateLength > 1e-4f ? Math.Clamp(a.StateTime / a.StateLength, 0f, 1f) : 1f;

    /// <summary>
    /// Sets up the push-off for a new bind: which way (the defender's block pose, else by the socket's height), the side
    /// it goes to (the side of the defender the socket is on, else the block's side), the world up, and the middle of the
    /// fight for an Around.
    /// </summary>
    private void PlanDeflect(Bind b, Entity attacker, Entity defender)
    {
        var dt = defender.Get<TransformComponent>();
        Vector3 up = Up(dt), left = Vector3.Cross(up, Facing(dt));
        SocketNow(b, 0f, out var socket, out _);
        Vector3 rel = socket - dt.Position.ToFloat();
        ref readonly var d = ref defender.Get<CombatActionComponent>();
        var node = BlockNodeOf(defender, d);
        float h = Vector3.Dot(rel, up);
        b.Deflect = node?.Deflect ?? BindMath.BandOf(h, LegBlockHeight, HighBlockHeight) switch
        {
            AttackHeight.High => BindDeflect.Up,
            AttackHeight.Low => BindDeflect.Down,
            _ => BindDeflect.Aside,
        };
        float across = Vector3.Dot(rel, left);
        float sideSign = MathF.Abs(across) > 0.05f ? MathF.Sign(across)
            : node != null ? (LeftLimb(node.Limb) ? 1f : -1f)
            : d.DefendSide != 0f ? MathF.Sign(d.DefendSide) : 1f;
        b.Side = left * sideSign;
        b.Up = up;
        Vector3 mid = (attacker.Get<TransformComponent>().Position.ToFloat() + dt.Position.ToFloat()) * 0.5f;
        b.Pivot = mid + up * Vector3.Dot(socket - mid, up);
        BindStrikePoint(b, 0f, out _, out var held);
        b.HeldStart = held;
        b.DefendBase = d.DefendPoint;
    }

    /// <summary>A bound defender's blocking limb goes with the push-off. True while it is holding a bind.</summary>
    private bool StepBoundDefense(Entity e, ref CombatActionComponent a, float dt, float speed)
    {
        if (a.Defense == AutoDefense.None || a.DefendFrom == Entity.Null || !_binds.TryGetValue(a.DefendFrom, out var b) || b.Defender != e) return false;
        if (!SkeletonHierarchy.IsAlive(a.DefendFrom) || !a.DefendFrom.Has<CombatActionComponent>()) return false;
        ref readonly var at = ref a.DefendFrom.Get<CombatActionComponent>();
        if (at.State != CombatActionState.Bound || !at.BindAttacker) return false;
        if (!BindStrikePoint(b, BindProgress(at), out var point, out _)) return false;
        // Where the limb met the blow, carried along with it (the guard moving, and the block pushing it off).
        a.DefendPoint = b.DefendBase + (point - b.HeldStart);
        SpringDamper.Step(ref a.DefendWeight, ref a.DefendVelocity, 1f, DefendFrequency * speed, DefendDamping, dt);
        a.DefendWeight = Math.Clamp(a.DefendWeight, 0f, 1.1f);
        return true;
    }

    /// <summary>The push-off is done: the reaction to it, by what was bound (a fist or a blade).</summary>
    private void FinishDeflect(Entity e, CombatWeaponPrototype? w, AttackDefinition? atk)
    {
        if (!_binds.TryGetValue(e, out var b)) return;
        BindStrikePoint(b, 1f, out var end, out _);
        LastDeflectEnd = (e, b.Deflect, b.HeldStart, end);
        Vector3 push = end - b.HeldStart;
        if (push.LengthSquared() < 1e-6f) return;
        Vector3 dir = Vector3.Normalize(push);
        if (!b.Blade)
        {
            // A fist or foot shoved off the line turns the body after it.
            _balance.Push(e, dir * UnarmedDeflectPush);
        }
        else
        {
            // A blade thrown off: the sword arm goes with it, and the defender has the opening for longer.
            if (PhysicalStrikes && atk != null) DeflectStrike(e, atk, -dir, BladeDeflectImpulse / MathF.Max(1e-3f, DeflectShare), end.ToDouble());
            if (SkeletonHierarchy.IsAlive(b.Defender) && b.Defender.Has<CombatActionComponent>())
            {
                ref var d = ref b.Defender.Get<CombatActionComponent>();
                if (d.CounterFrom == e) d.CounterWindow += BladeCounterBonus;
            }
        }
    }

    // =========================================================================================================
    // Blade binds
    // =========================================================================================================

    /// <summary>
    /// A weapon's blow stopped on a guarding weapon's rail (a blade on a blade, a hammer haft, a shield rim): it binds
    /// there instead of carrying on along its swing. The guard's damage rules still apply (DamageSystem resolves the
    /// block as before); this holds the striking edge on the socket and lets the block push it off. False when the blow
    /// was not stopped on a rail.
    /// </summary>
    private bool TryBladeBind(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, AttackDefinition atk, in CharacterRayHit hit, DamageInput input)
    {
        if (w.Kind is WeaponKind.Unarmed or WeaponKind.Firearm or WeaponKind.Bow || !w.HasMoves) return false;
        Entity target = hit.Target;
        if (!target.Has<CombatActionComponent>() || !target.Has<TransformComponent>()) return false;
        var defender = _damage.DefenderOf(target, out var guard, hit.Point.ToFloat());
        if (guard == null || defender.Rails == null) return false;
        var outcome = DefenseRules.Resolve(defender, input, hit.Collider.Zone, out var detail);
        if (outcome != DefenseOutcome.Blocked || detail.Rail == null) return false;
        BlockRailWorld rail = default;
        bool found = false;
        foreach (var r in defender.Rails) if (r.Name == detail.Rail) { rail = r; found = true; break; }
        if (!found) return false;

        // Where the swing crossed the rail: the closest points of the traced blow and the rail.
        Vector3 dir = input.Direction.LengthSquared() > 1e-8f ? Vector3.Normalize(input.Direction) : Facing(e.Get<TransformComponent>());
        Vector3 end = hit.Point.ToFloat(), start = end - dir * DefenseRules.RailTraceLength;
        BindMath.ClosestPoints(start, end, rail.A, rail.B, out var onBlow, out _);

        // The socket rides on the hand holding the guard.
        SkeletonHierarchy.BuildBoneNameMap(target, _clashBones);
        Entity hand = Entity.Null;
        string handName = string.Empty;
        float nearest = float.MaxValue;
        foreach (var name in new[] { "hand.R", "hand.L" })
        {
            if (!_clashBones.TryGetValue(name, out var bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
            float d = Vector3.Distance(SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation().ToFloat(), rail.A);
            if (d < nearest) { nearest = d; hand = bone; handName = name; }
        }
        if (hand == Entity.Null) return false;

        var b = new Bind { Defender = target, Blade = true, Slide = true };
        PlaceSocket(b, e, atk, hand, rail.A, rail.B, onBlow, dir, MathF.Max(0.01f, rail.Radius));
        Bound(e, ref a, atk, target, b, handName, input);
        return true;
    }

    /// <summary>Both sides into the bind on <paramref name="b"/>: the attacker held on the socket for its move's bind time,
    /// the defender (unless it blocked mid-move with a free limb) holding it there.</summary>
    private void Bound(Entity e, ref CombatActionComponent a, AttackDefinition atk, Entity target, Bind b, string guardBone, in DamageInput input)
    {
        Weights(a, out float strike);
        _binds[e] = b;
        float bindTime = atk.BindTime;
        a.BindAttacker = true;
        a.BindWith = target;
        a.BindStrike = strike;
        a.ChainQueued = false;
        Enter(ref a, CombatActionState.Bound, bindTime);
        ref var d2 = ref target.Get<CombatActionComponent>();
        if (d2.State is not (CombatActionState.Windup or CombatActionState.Active or CombatActionState.Recovery))
        {
            d2.BindAttacker = false;
            d2.BindWith = e;
            // The defender's timer runs at its own agility; scale so both let go together.
            Enter(ref d2, CombatActionState.Bound, bindTime * MathF.Max(0.1f, d2.Speed) / MathF.Max(0.1f, a.Speed));
        }
        if (d2.Defense != AutoDefense.None) d2.DefendFrom = e;
        PlanDeflect(b, e, target);
        BlockedBy(e, target, guardBone, bindTime / MathF.Max(0.1f, a.Speed));
        SocketNow(b, 0f, out var socket, out var normal);
        LastBind = (e, target, b.Blade, socket, normal, b.Deflect, b.HeldStart);
        BindCount++;
        _lastClash = (ClashOutcome.Bind, _lastClash.Item2, b.HeldStart.ToDouble());
    }
}
