using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Animation;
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
/// <see cref="StrikePoseConfigComponent.StrikeDistanceTolerance"/>, and inside a move's range window), then those of the
/// band wanted (one band away, then two, when none is), and draws one from the fighter's replicated
/// <see cref="SharedRandom"/>.</item>
/// <item><b>Aiming.</b> Every limb the pose stores converges on the opponent's vital spot for its band (or the move's own
/// <c>aim</c> when that is in the band) plus the limb's offset: through the windup the spot is followed, once the blow is
/// out it is held.</item>
/// <item><b>Landing.</b> Every one of those limbs is a hitting limb: each is swept through the active window (a clap's two
/// hands, a headbutt's head).</item>
/// </list>
/// A strike whose pose has no strike data keeps the single-limb aim of StrikeAimSystem.
/// </summary>
public sealed class StrikePoseSystem : EntitySystem
{
    [Dependency] private PoseCache _cache = default!;
    [Dependency] private CombatTargetSystem _targets = default!;
    [Dependency] private VitalPointSystem _vitals = default!;

    public static StrikePoseConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<StrikePoseConfigComponent>() ? e.Get<StrikePoseConfigComponent>() : new StrikePoseConfigComponent();

    /// <summary>Last pose-graph pick (tests, debug): the node, the band wanted, the band it came from, how many fit the
    /// distance, and how many of those were drawn from.</summary>
    public (string Name, AttackHeight Want, AttackHeight Band, int ByDistance, int Drawn) LastStrikePick { get; private set; }

    private readonly Dictionary<CombatWeaponPrototype, int> _limbRevisions = new();
    private readonly List<int> _pickPool = new();
    private readonly List<int> _pickNear = new();

    /// <summary>The strike a pool entry throws: itself, or the strike a windup carries on into.</summary>
    public static AttackDefinition? StrikeOf(CombatWeaponPrototype w, AttackDefinition node) =>
        node.Stage == PoseStage.Windup && w.IsPoseGraph ? w.AutoStrike(node) : node;

    /// <summary>The strike data of a move's pose (its upper-body pose, else its legs' pose), or null.</summary>
    public PoseStrike? PoseStrikeOf(AttackDefinition atk, Entity? rig = null)
    {
        PoseStrike? Of(ProtoId<PosePrototype> id)
        {
            if (!id.IsValid) return null;
            if (rig is { } body && NaturalWeaponsComponent.LeadsLeft(body))
            {
                id = PoseCache.MirroredId(id.Id!);
                _cache.TryGet(id, out _);
            }
            var strike = Proto.TryIndex<PosePrototype>(id.Id!)?.Strike;
            return strike is { Effectors.Count: > 0 } ? strike : null;
        }
        return Of(atk.Pose) ?? Of(atk.LegsPose);
    }

    public WeaponDefinitionPrototype? HeldBlade(Entity rig)
    {
        var weapons = new WeaponView(rig);
        return weapons.Current >= 0 && weapons.IdAt(weapons.Current) is { } id
            ? Proto.TryIndex<WeaponDefinitionPrototype>(id) : null;
    }

    private static Vector3 Extension(PoseStrike? pose, float length) =>
        pose?.Effectors.FirstOrDefault(x => x.BladeSpan != Vector3.Zero && pose.Aims(x.Bone))?.Extension(length) ?? default;

    /// <summary>The band (high, middle, low) a strike goes to: its pose's, else its aim's, else its height.</summary>
    public AttackHeight StrikeBand(AttackDefinition atk)
    {
        if (PoseStrikeOf(atk) is { } s) return s.Band;
        if (!string.IsNullOrEmpty(atk.Aim) && !string.Equals(atk.Aim, "None", StringComparison.OrdinalIgnoreCase)) return TargetBands.SpotBand(atk.Aim);
        return atk.Height;
    }

    /// <summary>The distance (m) a strike is made for (0: any).</summary>
    public float StrikeDistance(AttackDefinition atk) => PoseStrikeOf(atk)?.Distance ?? 0f;

    /// <summary>
    /// Pose graph pick (see the type's summary): button, then distance, then band, then a draw from the shared random.
    /// Someone lying on the floor in front: any press takes the kicks (feet), whichever button. Returns -1 when nothing fits.
    /// </summary>
    public int PickPose(Entity e, CombatWeaponPrototype w, IEnumerable<int> candidates, MoveInput input, AttackHeight? wanted)
    {
        // Apply the currently registered pose data before deciding whether a candidate is a kick.
        if (!_limbRevisions.TryGetValue(w, out int revision) || revision != _cache.Revision)
            _limbRevisions[w] = _cache.Revision;
        float dist = _targets.NearestOpponent(e, out Entity nearest);
        bool down = nearest != Entity.Null && CombatRules.IsDown(nearest) && dist <= CombatTargetSystem.Config(e).DownKickRange;
        if (nearest == Entity.Null) dist = -1f;

        // Only with a limb that is free, and the clinch's own moves only in one.
        bool clinched = e.Get<CombatActionComponent>().ClinchWith != Entity.Null;
        bool Offered(int i) => (clinched || !w.Moves[i].Clinch) && FreeLimbStrikeSystem.CanUse(e, w, StrikeOf(w, w.Moves[i]) ?? w.Moves[i]);
        _pickPool.Clear();
        // Someone lying on the floor in front: any press is a kick at them, whichever button (fists don't reach the floor),
        // from this pose's pool or else the guard's (a punch's recovery or the alternate guard only lead on to punches).
        if (down)
            foreach (int i in candidates.Concat(CombatRules.PressPool(w, CombatRules.GuardIndex(w))))
                if (i >= 0 && i < w.Moves.Count && StrikeOf(w, w.Moves[i]) is { Limb: AttackLimb.FootL or AttackLimb.FootR } && Offered(i) && !_pickPool.Contains(i)) _pickPool.Add(i);
        if (_pickPool.Count == 0)
            foreach (int i in candidates)
                if (i >= 0 && i < w.Moves.Count && Offered(i)) _pickPool.Add(i);
        if (_pickPool.Count == 0) return -1;
        // An explicit heavy press loads a windup if the current graph offers one.
        if (!down && input == MoveInput.Heavy && _pickPool.Any(i => w.Moves[i].Stage == PoseStage.Windup))
            _pickPool.RemoveAll(i => w.Moves[i].Stage != PoseStage.Windup);
        if (!down && input == MoveInput.Light && _pickPool.Any(i => w.Moves[i].Stage == PoseStage.Strike))
            _pickPool.RemoveAll(i => w.Moves[i].Stage != PoseStage.Strike);

        // Distance first: the moves made for where the opponent is (in their range window, and near their strike
        // distance). None: the ones whose strike distance is nearest.
        var poseCfg = Config(e);
        _pickNear.Clear();
        float length = Proto.TryIndex<WeaponDefinitionPrototype>(w.ID)?.MeleeLength() ?? 0f;
        float Gap(int i)
        {
            var m = w.Moves[i];
            if (dist < 0f) return 0f;
            if (m.HasRange && (dist < m.MinRange || dist > m.MaxRange)) return MathF.Min(MathF.Abs(dist - m.MinRange), MathF.Abs(dist - m.MaxRange)) + poseCfg.StrikeDistanceTolerance;
            var s = StrikeOf(w, m);
            var strike = s != null ? PoseStrikeOf(s, e) : null;
            float d = strike is { Distance: > 0f } ? strike.Distance + Extension(strike, length).Z : 0f;
            return d <= 0f ? 0f : MathF.Max(0f, MathF.Abs(dist - d) - poseCfg.StrikeDistanceTolerance);
        }
        float bestGap = float.MaxValue;
        foreach (int i in _pickPool) bestGap = MathF.Min(bestGap, Gap(i));
        foreach (int i in _pickPool) if (Gap(i) <= bestGap + 1e-4f) _pickNear.Add(i);

        // Match only after the input and range filters. An explicit directional input still wins.
        ref var a = ref e.Get<CombatActionComponent>();
        CombatRules.EnsureSeed(e, ref a);
        string? matched = null;
        AttackHeight want = wanted ?? AttackHeight.Mid;
        if (wanted == null && !down && nearest != Entity.Null)
        {
            if (MatchStrikePoint(e, nearest, w))
            {
                var choice = _matches[_matches.Count == 1 ? 0 : a.Random.Range(_matches.Count)];
                a.AutoSpot = choice.Spot;
                a.AutoBand = StrikeBand(StrikeOf(w, w.Moves[choice.Index])!);
                LastStrikePick = (w.Moves[choice.Index].Name, a.AutoBand, a.AutoBand, _pickNear.Count, _matches.Count);
                return choice.Index;
            }
            if (ClosestVital(e, nearest, out var autoBand, out var autoSpot, out _))
            {
                want = autoBand;
                matched = autoSpot;
            }
        }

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

    private readonly List<(int Index, string Spot)> _matches = new();

    // Choose the strike that needs the least correction to reach a live vital. The chosen spot
    // stays fixed by name for the swing, so normal tracking and evade locks still apply.
    private bool MatchStrikePoint(Entity e, Entity target, CombatWeaponPrototype w)
    {
        if (!e.Has<TransformComponent>() || !_pickNear.Any(i => StrikeOf(w, w.Moves[i]) is { } s
            && PoseStrikeOf(s)?.EffectiveHeight != null)) return false;

        var transform = e.Get<TransformComponent>();
        _matches.Clear();
        double best = double.PositiveInfinity;
        foreach (int index in _pickNear)
        {
            if (StrikeOf(w, w.Moves[index]) is not { Kind: MoveKind.Strike } attack) continue;
            var pose = PoseStrikeOf(attack, e);
            // Mixed graphs can contain both measured and legacy keys.
            var local = pose?.EffectiveHeight is { } height
                ? new Vector3(pose.Center.X, height, pose.Distance)
                : StrikeZones.Point(StrikeBand(attack), pose?.Distance ?? 0f);
            local += Extension(pose, Proto.TryIndex<WeaponDefinitionPrototype>(w.ID)?.MeleeLength() ?? 0f);
            var point = transform.Position + Vector3.Transform(local, transform.Rotation).ToDouble();
            string? closest = null;
            double gap = double.PositiveInfinity;
            foreach (string name in TargetBands.VitalSpots)
            {
                if (!_vitals.TryVitalPoint(target, name, attack, out var vital)) continue;
                double d = Vector3D.Distance(point, vital);
                if (d < gap) { gap = d; closest = name; }
            }
            if (closest == null || gap > best + 1e-4) continue;
            if (gap < best - 1e-4) _matches.Clear();
            best = Math.Min(best, gap);
            _matches.Add((index, closest));
        }
        return _matches.Count > 0;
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
        var probe = new AttackDefinition { Limb = Config(e).ClosestVitalLimb };
        foreach (var name in TargetBands.VitalSpots)
        {
            if (!_vitals.TryVitalPoint(target, name, probe, out var at)) continue;
            for (int b = 0; b < 3; b++)
            {
                float d = (float)Vector3D.Distance(at, points[b]);
                if (d < distance) { distance = d; band = StrikeZones.Bands[b]; spot = name; }
            }
        }
        return spot.Length > 0;
    }

    /// <summary>The spot a strike was matched to when it was thrown, if the strike goes to that band (else null).</summary>
    public static string? MatchedSpot(in CombatActionComponent a, AttackHeight strikeBand) =>
        a.AutoSpot != null && a.AutoBand == strikeBand ? a.AutoSpot : null;

    /// <summary>The vital spot a strike pose goes for: the move's own aim when it is in the pose's band, else the band's.</summary>
    public string PoseSpot(Entity e, AttackDefinition atk, PoseStrike strike) => PoseSpot(atk, strike, Config(e));

    public static string PoseSpot(AttackDefinition atk, PoseStrike strike, StrikePoseConfigComponent? cfg = null)
    {
        if (!string.IsNullOrEmpty(atk.Aim) && TargetBands.SpotBand(atk.Aim) == strike.Band && TargetBands.VitalSpots.Contains(atk.Aim)) return atk.Aim!;
        var prefixes = (cfg ?? new StrikePoseConfigComponent()).LegBonePrefixes;
        bool leg = strike.ActiveTarget() is { Length: > 0 } target
            ? prefixes.Any(p => target.StartsWith(p, StringComparison.Ordinal))
            : strike.Effectors.Count > 0 && strike.Effectors.All(x => prefixes.Any(p => x.Bone.StartsWith(p, StringComparison.Ordinal)));
        return TargetBands.BandSpot(strike.Band, leg);
    }

    /// <summary>Where a strike pose's limb is being sent (world): the vital spot plus its offset in the attacker's frame.</summary>
    public static Vector3D<double> PoseAimTarget(Entity rig, in CombatActionComponent a, PoseStrikeEffector limb) =>
        a.AimPoint + Vector3.Transform(limb.Offset, rig.Get<TransformComponent>().Rotation).ToDouble();

    /// <summary>Where the hand of a strike pose's limb goes (world): the weapon's tip lands on the aim target, so the hand
    /// stands back from it by the hand-to-tip vector (none for fists and feet).</summary>
    public static Vector3D<double> PoseAimHand(Entity rig, in CombatActionComponent a, PoseStrikeEffector limb) =>
        PoseAimTarget(rig, a, limb) - Vector3.Transform(limb.Tip, rig.Get<TransformComponent>().Rotation).ToDouble();

    /// <summary>The bones IK can move onto a target (the ends of the arm and leg chains), for <paramref name="e"/>'s config.</summary>
    public static bool Steerable(Entity e, string bone) => Config(e).SteerableBones.Contains(bone, StringComparer.Ordinal);

    /// <summary>The default steerable bones (ends of the arm and leg chains).</summary>
    public static bool Steerable(string bone) =>
        new StrikePoseConfigComponent().SteerableBones.Contains(bone, StringComparer.Ordinal);
}
