using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Strike poses (<see cref="PosePrototype.Strike"/>, captured in the Animation Editor from its high, middle and low
/// points) in a fight.
/// <list type="bullet">
/// <item><b>Picking.</b> A press in a pose graph takes the pool's poses for its button (a windup for heavy, a strike for
/// light), keeps those made for the distance to the opponent (<see cref="PoseStrike.Distance"/> within
/// <see cref="StrikeDistanceTolerance"/>, and inside a move's range window), then those of the band wanted (one band away,
/// then two, when none is), and draws one from the fighter's replicated <see cref="SharedRandom"/>.</item>
/// <item><b>Aiming.</b> Every limb the pose stores converges on the opponent's vital spot for its band (or the move's own
/// <c>aim</c> when that is in the band) plus the limb's offset: through the windup the spot is followed, once the blow is
/// out it is held.</item>
/// <item><b>Landing.</b> Every one of those limbs is a hitting limb: each is swept through the active window (a clap's two
/// hands, a headbutt's head).</item>
/// </list>
/// A strike whose pose has no strike data keeps the single-limb aim of CombatActionSystem.Aim.
/// </summary>
public sealed partial class CombatActionSystem
{
    /// <summary>How far (m) from a strike's distance the opponent may be for the strike to count as made for it.</summary>
    public float StrikeDistanceTolerance = 0.3f;

    /// <summary>Last pose-graph pick (tests, debug): the node, the band wanted, the band it came from, how many fit the
    /// distance, and how many of those were drawn from.</summary>
    public (string Name, AttackHeight Want, AttackHeight Band, int ByDistance, int Drawn) LastStrikePick { get; private set; }

    /// <summary>Limbs swept by the last pose strike (tests, debug).</summary>
    public readonly List<string> LastStrikeBones = new();

    private readonly Dictionary<(Entity, string), Vector3D<double>> _lastBoneTip = new();

    private void ForgetTips(Entity e)
    {
        _lastTip.Remove(e);
        if (_lastBoneTip.Count == 0) return;
        foreach (var key in _lastBoneTip.Keys.Where(k => k.Item1 == e).ToList()) _lastBoneTip.Remove(key);
    }

    /// <summary>The strike a pool entry throws: itself, or the strike a windup carries on into.</summary>
    public static AttackDefinition? StrikeOf(CombatWeaponPrototype w, AttackDefinition node) =>
        node.Stage == PoseStage.Windup && w.IsPoseGraph ? w.AutoStrike(node) : node;

    /// <summary>The strike data of a move's pose (its upper-body pose, else its legs' pose), or null.</summary>
    public PoseStrike? PoseStrikeOf(AttackDefinition atk)
    {
        PoseStrike? Of(ProtoId<PosePrototype> id)
        {
            if (!id.IsValid) return null;
            var strike = Proto.TryIndex<PosePrototype>(id.Id!)?.Strike;
            return strike is { Effectors.Count: > 0 } ? strike : null;
        }
        return Of(atk.Pose) ?? Of(atk.Legs);
    }

    /// <summary>The band (high, middle, low) a strike goes to: its pose's, else its aim's, else its height.</summary>
    public AttackHeight StrikeBand(AttackDefinition atk)
    {
        if (PoseStrikeOf(atk) is { } s) return s.Band;
        if (!string.IsNullOrEmpty(atk.Aim) && !string.Equals(atk.Aim, "None", StringComparison.OrdinalIgnoreCase)) return TargetBands.SpotBand(atk.Aim);
        return atk.Height;
    }

    /// <summary>The distance (m) a strike is made for (0: any).</summary>
    public float StrikeDistance(AttackDefinition atk) => PoseStrikeOf(atk)?.Distance ?? 0f;

    private readonly List<int> _pickPool = new();
    private readonly List<int> _pickNear = new();

    /// <summary>The seed a fighter draws from: the replicated one, or one made from the entity when nothing has seeded it
    /// yet (single player).</summary>
    private static void EnsureSeed(Entity e, ref CombatActionComponent a)
    {
        if (a.Random.Seed != 0) return;
        a.Random.Seed = SharedRandom.Hash(0x5EEDu, (uint)e.Id) | 1u;
    }

    /// <summary>
    /// Pose graph pick (see the type's summary): button, then distance, then band, then a draw from the shared random.
    /// Someone lying on the floor in front: any press takes the kicks (feet), whichever button. Returns -1 when nothing fits.
    /// </summary>
    private int PickPose(Entity e, CombatWeaponPrototype w, IEnumerable<int> candidates, MoveInput input, AttackHeight? wanted)
    {
        float dist = NearestOpponent(e, out Entity nearest);
        // No band asked for: the one whose strike point the opponent's nearest vital spot is closest to (only for a
        // strike; the spot is what the blow then goes for).
        string? matched = null;
        AttackHeight want = wanted ?? AttackHeight.Mid;
        if (wanted == null && nearest != Entity.Null && ClosestVital(e, nearest, out var autoBand, out var autoSpot, out _))
        {
            want = autoBand;
            matched = autoSpot;
        }
        bool down = nearest != Entity.Null && IsDown(nearest) && dist <= DownKickRange;
        if (nearest == Entity.Null) dist = -1f;

        _pickPool.Clear();
        // Someone lying on the floor in front: any press is a kick at them, whichever button (fists don't reach the floor),
        // from this pose's pool or else the guard's (a punch's recovery or the alternate guard only lead on to punches).
        if (down)
            foreach (int i in candidates.Concat(PressPool(w, GuardIndex(w))))
                if (i >= 0 && i < w.Moves.Count && StrikeOf(w, w.Moves[i]) is { Limb: AttackLimb.FootL or AttackLimb.FootR } && !_pickPool.Contains(i)) _pickPool.Add(i);
        if (_pickPool.Count == 0)
            foreach (int i in candidates)
                // A press picks a strike straight out of the pool: windups are never picked (no button loads a heavy blow).
                if (i >= 0 && i < w.Moves.Count && w.Moves[i].Stage != PoseStage.Windup) _pickPool.Add(i);
        if (_pickPool.Count == 0) return -1;

        // Distance first: the moves made for where the opponent is (in their range window, and near their strike
        // distance). None: the ones whose strike distance is nearest.
        _pickNear.Clear();
        float Gap(int i)
        {
            var m = w.Moves[i];
            if (dist < 0f) return 0f;
            if (m.HasRange && (dist < m.MinRange || dist > m.MaxRange)) return MathF.Min(MathF.Abs(dist - m.MinRange), MathF.Abs(dist - m.MaxRange)) + StrikeDistanceTolerance;
            var s = StrikeOf(w, m);
            float d = s != null ? StrikeDistance(s) : 0f;
            return d <= 0f ? 0f : MathF.Max(0f, MathF.Abs(dist - d) - StrikeDistanceTolerance);
        }
        float bestGap = float.MaxValue;
        foreach (int i in _pickPool) bestGap = MathF.Min(bestGap, Gap(i));
        foreach (int i in _pickPool) if (Gap(i) <= bestGap + 1e-4f) _pickNear.Add(i);

        // Then the band, then the shared random.
        ref var a = ref e.Get<CombatActionComponent>();
        EnsureSeed(e, ref a);
        int pick = TargetBands.PickRandom(_pickNear, i => StrikeOf(w, w.Moves[i]) is { } s ? StrikeBand(s) : AttackHeight.Mid, null, want, ref a.Random, out var band);
        if (pick < 0) return -1;
        int chosen = _pickNear[pick];
        int drawn = 0;
        foreach (int i in _pickNear)
            if (TargetBands.Steps(StrikeOf(w, w.Moves[i]) is { } s ? StrikeBand(s) : AttackHeight.Mid, want) == TargetBands.Steps(band, want)) drawn++;
        LastStrikePick = (w.Moves[chosen].Name, want, band, _pickNear.Count, drawn);
        bool strikes = StrikeOf(w, w.Moves[chosen]) is { Kind: MoveKind.Strike };
        a.AutoSpot = strikes ? matched : null;
        a.AutoBand = want;
        return chosen;
    }

    /// <summary>
    /// The opponent's vital spot nearest one of the strike points (high, middle, low: <see cref="StrikeZones.Point"/> in
    /// front of <paramref name="e"/> at arm's reach), that point's band and how far apart they are. False when no spot can
    /// be found on <paramref name="target"/>.
    /// </summary>
    public bool ClosestVital(Entity e, Entity target, out AttackHeight band, out string spot, out float distance)
    {
        band = AttackHeight.Mid; spot = string.Empty; distance = float.MaxValue;
        if (!e.Has<TransformComponent>() || !SkeletonHierarchy.IsAlive(target)) return false;
        var t = e.Get<TransformComponent>();
        Span<Vector3D<double>> points = stackalloc Vector3D<double>[3];
        for (int b = 0; b < 3; b++) points[b] = t.Position + Vector3.Transform(StrikeZones.Point(StrikeZones.Bands[b]), t.Rotation).ToDouble();
        foreach (var name in TargetBands.VitalSpots)
        {
            if (!TryVitalPoint(target, name, ClosestVitalProbe, out var at)) continue;
            for (int b = 0; b < 3; b++)
            {
                float d = (float)Vector3D.Distance(at, points[b]);
                if (d < distance) { distance = d; band = StrikeZones.Bands[b]; spot = name; }
            }
        }
        return spot.Length > 0;
    }

    /// <summary>The limb ClosestVital reads sided spots (temple, ribs, thigh) for: a right hand's.</summary>
    private static readonly AttackDefinition ClosestVitalProbe = new() { Limb = AttackLimb.HandR };

    /// <summary>The spot a strike was matched to when it was thrown, if the strike goes to that band (else null).</summary>
    public static string? MatchedSpot(in CombatActionComponent a, AttackHeight strikeBand) =>
        a.AutoSpot != null && a.AutoBand == strikeBand ? a.AutoSpot : null;

    // =========================================================================================================
    // Aim and sweep of a strike pose's limbs
    // =========================================================================================================

    /// <summary>The vital spot a strike pose goes for: the move's own aim when it is in the pose's band, else the band's.</summary>
    public static string PoseSpot(AttackDefinition atk, PoseStrike strike)
    {
        if (!string.IsNullOrEmpty(atk.Aim) && TargetBands.SpotBand(atk.Aim) == strike.Band && TargetBands.VitalSpots.Contains(atk.Aim)) return atk.Aim!;
        bool leg = strike.Effectors.Count > 0 && strike.Effectors.All(x => x.Bone.StartsWith("foot", StringComparison.Ordinal) || x.Bone.StartsWith("shin", StringComparison.Ordinal));
        return TargetBands.BandSpot(strike.Band, leg);
    }

    /// <summary>
    /// The aim of a strike pose (true: handled): the vital spot followed through the windup (or the first part of a strike
    /// thrown straight from a pose), held once the blow is out; the weight eases in the same way as the single-limb aim.
    /// </summary>
    private bool StepPoseAim(Entity e, ref CombatActionComponent a, AttackDefinition atk, Entity target, bool direct, float dt)
    {
        var strike = PoseStrikeOf(atk);
        if (strike == null) { a.PoseAim = false; return false; }
        a.AimOffset = Vector3.Zero;
        if (a.State != CombatActionState.Windup && !direct && a.PoseAim) return true; // committed
        string spot = a.AimOverride ?? MatchedSpot(a, strike.Band) ?? PoseSpot(atk, strike);
        // Strike lock: the vital point is taken once, when the move starts, and held there in the world.
        Vector3D<double> vital = a.AimLockPoint;
        if (!(a.AimLocked && StrikeLock))
        {
            if (!TryVitalPoint(target, spot, atk, out vital))
            {
                a.AimWeight = MathF.Max(0f, a.AimWeight - dt * 6f);
                return true;
            }
            if (StrikeLock) { a.AimLocked = true; a.AimLockPoint = vital; LastLock = (e, spot, vital); }
        }
        a.AimPoint = vital;
        a.AimBone = spot;
        a.AimVital = vital;
        a.PoseAim = true;
        float progress = a.StateLength > 1e-4f ? Math.Clamp(a.StateTime / (a.StateLength * (direct ? DirectAimShare : 1f)), 0f, 1f) : 1f;
        if (a.Countering || (a.State != CombatActionState.Windup && !direct)) progress = 1f;
        a.AimWeight = MathF.Max(a.AimWeight, progress * progress * (3f - 2f * progress));
        var t = e.Get<TransformComponent>();
        LastAim = (e, spot, vital, t.Position);
        return true;
    }

    /// <summary>Where a strike pose's limb is being sent (world): the vital spot plus its offset in the attacker's frame.</summary>
    public static Vector3D<double> PoseAimTarget(Entity rig, in CombatActionComponent a, PoseStrikeEffector limb) =>
        a.AimPoint + Vector3.Transform(limb.Offset, rig.Get<TransformComponent>().Rotation).ToDouble();

    /// <summary>Where the hand of a strike pose's limb goes (world): the weapon's tip lands on the aim target, so the hand
    /// stands back from it by the hand-to-tip vector (none for fists and feet).</summary>
    public static Vector3D<double> PoseAimHand(Entity rig, in CombatActionComponent a, PoseStrikeEffector limb) =>
        PoseAimTarget(rig, a, limb) - Vector3.Transform(limb.Tip, rig.Get<TransformComponent>().Rotation).ToDouble();

    /// <summary>The bones IK can move onto a target (the ends of the arm and leg chains).</summary>
    public static bool Steerable(string bone) => bone is "hand.L" or "hand.R" or "foot.L" or "foot.R";

    /// <summary>Hit radius of a striking bone: a foot is broad, an elbow, knee or head a little broader than a fist. The weapon's
    /// own <see cref="CombatWeaponPrototype.SweepRadius"/> (when set) replaces the engine default it scales.</summary>
    private float BoneSweepRadius(CombatWeaponPrototype w, string bone)
    {
        float baseRadius = BaseSweepRadius(w);
        if (w.Kind != WeaponKind.Unarmed) return baseRadius;
        return bone.StartsWith("foot", StringComparison.Ordinal) ? baseRadius * 1.75f
            : bone == "head" || bone.StartsWith("forearm", StringComparison.Ordinal) || bone.StartsWith("shin", StringComparison.Ordinal) ? baseRadius * 1.4f
            : baseRadius;
    }

    /// <summary>The active window's hit test of a strike pose: every limb it stores is swept (true: handled).</summary>
    private bool SweepPoseStrike(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, AttackDefinition atk, Vector3 facing)
    {
        var strike = PoseStrikeOf(atk);
        if (strike == null || atk.HasChain) return false;
        LastStrikeBones.Clear();
        bool any = false;
        foreach (var limb in strike.Effectors)
        {
            if (!TryLiveLimb(e, Asswipe.Client.Systems.Animation.AttackAnimationSystem.StrikeRootBone(limb.Bone), limb.Bone, out var root, out var tip)
                && !_attackAnim.TryStrikeBone(e, atk, a, limb, out root, out tip)) continue;
            any = true;
            LastStrikeBones.Add(limb.Bone);
            // The blow is the fist (foot, elbow...) and the part of the limb just behind it; with a weapon it is the weapon,
            // from the hand out to its tip.
            if (limb.Tip != Vector3.Zero)
            {
                root = tip;
                tip += Vector3.Transform(limb.Tip, e.Get<TransformComponent>().Rotation).ToDouble();
            }
            else root = root + (tip - root) * 0.5;
            var key = (e, limb.Bone);
            if (_lastBoneTip.TryGetValue(key, out var prev) && _dt > 1e-4f) _tipVelocity[e] = ((tip - prev) / _dt).ToFloat();
            bool hit = Cast(e, ref a, w, atk, root, tip, facing, BoneSweepRadius(w, limb.Bone));
            if (!hit && _lastBoneTip.TryGetValue(key, out var last)) Cast(e, ref a, w, atk, last, tip, facing, BoneSweepRadius(w, limb.Bone));
            _lastBoneTip[key] = tip;
        }
        return any;
    }
}
