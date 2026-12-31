using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// The active window's hit test for melee blows: an attack with animation overrides sweeps its striking limb (from the
/// shoulder or hip out to the hand or foot plus the weapon's length, or the drawn blade itself), an attack without
/// overrides falls back to a straight cast in front of the chest. A strike pose sweeps every limb it stores. Bare-handed
/// blows hit by closing speed, and each target is hit once per swing. Tuned by <see cref="MeleeSweepConfigComponent"/>.
/// </summary>
public sealed class MeleeSweepSystem : EntitySystem
{
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private AttackAnimationSystem _attackAnim = default!;
    [Dependency] private WeaponReachSystem _reach = default!;
    [Dependency] private BladeGeometrySystem _blades = default!;
    [Dependency] private StrikeContactSystem _contact = default!;
    [Dependency] private StrikeImpactSystem _impact = default!;
    [Dependency] private StrikePoseSystem _poses = default!;
    [Dependency] private ParrySystem _parry = default!;
    [Dependency] private BladeContactSystem _bladeContact = default!;
    [Dependency] private CombatWeaponrySystem _weaponry = default!;

    public static MeleeSweepConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<MeleeSweepConfigComponent>() ? e.Get<MeleeSweepConfigComponent>() : new MeleeSweepConfigComponent();
    /// <summary>Where the last limb sweep's tip was (per attacker), so the next frame sweeps the arc between.</summary>
    private readonly Dictionary<Entity, Vector3D<double>> _lastTip = new();
    /// <summary>The striking fist's (or foot's) velocity this frame, from the arc its tip swept (per attacker, m/s).</summary>
    private readonly Dictionary<Entity, Vector3> _tipVelocity = new();
    private readonly Dictionary<(Entity, string), Vector3D<double>> _lastBoneTip = new();
    private readonly Dictionary<(Entity, string), Vector3D<double>> _lastShapePos = new();
    private readonly Dictionary<(Entity, string), (Vector3D<double> A, Vector3D<double> B)> _lastShapeSeg = new();
    private readonly Dictionary<Entity, (Vector3D<double> Root, Vector3D<double> Tip)> _lastLimbSeg = new();
    /// <summary>The targets this frame's sweep touched (cleared before each sweep).</summary>
    private readonly HashSet<Entity> _touched = new();
    private float _dt;
    private IReadOnlyList<Entity> _entities = Array.Empty<Entity>();
    private float? _sweepRadiusOverride;
    private float? _unarmedSweepRadiusOverride;

    /// <summary>Default sweep radius of an armed blow (m); a weapon's own <see cref="CombatWeaponPrototype.SweepRadius"/> overrides it.</summary>
    public float SweepRadius
    {
        get => _sweepRadiusOverride ?? new MeleeSweepConfigComponent().SweepRadius;
        set => _sweepRadiusOverride = value;
    }

    /// <summary>Default sweep radius of a fist or foot (m): about the fist itself. A weapon's own <see cref="CombatWeaponPrototype.SweepRadius"/> overrides it.</summary>
    public float UnarmedSweepRadius
    {
        get => _unarmedSweepRadiusOverride ?? new MeleeSweepConfigComponent().UnarmedSweepRadius;
        set => _unarmedSweepRadiusOverride = value;
    }
    /// <summary>Last bare-handed blow (tests, debug): closing speed (m/s), nominal speed, and the damage scale it gave.</summary>
    public (float Closing, float Nominal, float Scale) LastUnarmedImpact { get; private set; }

    /// <summary>Last limb sweep segments (tests, debug): from, to.</summary>
    public readonly List<(Vector3D<double> From, Vector3D<double> To)> LastSweeps = new();

    /// <summary>One limb sweep as cast: the segment, its radius, whether it struck anything, and when (<see cref="SweepClock"/>).</summary>
    public sealed class SweepRecord
    {
        public Vector3D<double> From, To;
        public float Radius, Time;
        public bool Hit;
    }

    /// <summary>Recent limb sweeps with their radius and outcome (debug overlay's <c>sweeps</c> layer, tests).</summary>
    public readonly List<SweepRecord> RecentSweeps = new();
    /// <summary>Seconds of combat time since start (stamps <see cref="SweepRecord.Time"/>).</summary>
    public float SweepClock;

    /// <summary>Limbs swept by the last pose strike (tests, debug).</summary>
    public readonly List<string> LastStrikeBones = new();

    /// <summary>Sets the frame's delta time, advances the sweep clock and keeps the frame's entity list for blade contact.</summary>
    public void BeginFrame(float dt, IReadOnlyList<Entity> entities)
    {
        _dt = dt;
        SweepClock += dt;
        _entities = entities;
    }
    /// <summary>The striking fist's (or foot's) velocity this frame (m/s), when the sweep has an arc.</summary>
    public bool TryTipVelocity(Entity e, out Vector3 velocity) => _tipVelocity.TryGetValue(e, out velocity);

    /// <summary>The weapon's sweep radius before any limb scaling: its own <see cref="CombatWeaponPrototype.SweepRadius"/> when
    /// set, else the engine default for armed or bare-handed blows.</summary>
    public float BaseSweepRadius(Entity e, CombatWeaponPrototype w)
    {
        if (w.SweepRadius > 0f) return w.SweepRadius;
        var cfg = Config(e);
        return w.Kind != WeaponKind.Unarmed
            ? _sweepRadiusOverride ?? cfg.SweepRadius
            : _unarmedSweepRadiusOverride ?? cfg.UnarmedSweepRadius;
    }

    /// <summary>Hit radius of a striking bone: a foot is broad, an elbow, knee or head a little broader than a fist.</summary>
    private float BoneSweepRadius(Entity e, CombatWeaponPrototype w, string bone)
    {
        var cfg = Config(e);
        float baseRadius = BaseSweepRadius(e, w);
        if (w.Kind != WeaponKind.Unarmed) return baseRadius;
        return bone.StartsWith(cfg.FootBonePrefix, StringComparison.Ordinal) ? baseRadius * cfg.FootRadiusScale
            : bone == cfg.HeadBone || bone.StartsWith(cfg.ForearmBonePrefix, StringComparison.Ordinal) || bone.StartsWith(cfg.ShinBonePrefix, StringComparison.Ordinal) ? baseRadius * cfg.LimbRadiusScale
            : baseRadius;
    }

    private readonly List<(Entity, string)> _deadShapeKeys = new();
    private readonly List<(Entity, string)> _deadBoneKeys = new();

    public void ForgetTips(Entity e)
    {
        _lastTip.Remove(e);
        _tipVelocity.Remove(e);
        _lastLimbSeg.Remove(e);
        _deadShapeKeys.Clear();
        foreach (var key in _lastShapePos.Keys) if (key.Item1 == e) _deadShapeKeys.Add(key);
        for (int i = 0; i < _deadShapeKeys.Count; i++) _lastShapePos.Remove(_deadShapeKeys[i]);
        _deadShapeKeys.Clear();
        foreach (var key in _lastShapeSeg.Keys) if (key.Item1 == e) _deadShapeKeys.Add(key);
        for (int i = 0; i < _deadShapeKeys.Count; i++) _lastShapeSeg.Remove(_deadShapeKeys[i]);
        _deadBoneKeys.Clear();
        foreach (var key in _lastBoneTip.Keys) if (key.Item1 == e) _deadBoneKeys.Add(key);
        for (int i = 0; i < _deadBoneKeys.Count; i++) _lastBoneTip.Remove(_deadBoneKeys[i]);
    }

    /// <summary>Sample the drawn blade or striking limb before the first active step, never the end of a previous swing.</summary>
    public void BeginSwing(Entity e, CombatWeaponPrototype? weapon, in CombatActionComponent action)
    {
        ForgetTips(e);
        var started = new StrikeStartedEvent();
        EventBus.Raise(e, ref started);
        if (weapon == null) return;

        // Snapshot initial live weapon HitShapes (for zero-tunneling continuous capsule sweeps!)
        if (weapon.Kind != WeaponKind.Unarmed && _blades.TryBladeSegment(e, out _, out var tip, out _, out _))
        {
            _lastTip[e] = tip;
            foreach (var shape in _blades.HitShapesOf(e))
            {
                if ((shape.B - shape.A).LengthSquared <= 1e-6)
                    _lastShapePos[(e, shape.Name)] = shape.B;
                else
                    _lastShapeSeg[(e, shape.Name)] = (shape.A, shape.B);
            }
            return;
        }

        // Snapshot initial unarmed striking limb segment (forearm->hand, upper_arm->forearm, thigh->shin, shin->foot)
        AttackLimb limb = AttackLimb.HandR;
        if (CombatRules.CurrentAttack(weapon, action) is { } atk) limb = atk.Limb;
        else if (e.Has<CombatStyleComponent>() && e.Get<CombatStyleComponent>().ActiveTechnique != CombatTechniqueKind.None)
            limb = CombatStyleCatalog.SpecOf(e.Get<CombatStyleComponent>().ActiveTechnique).Limb;

        var phys = CombatRules.PhysicalLimb(e, limb);
        if (TryStrikingCapsule(e, phys, out var r0, out var t0))
        {
            _lastLimbSeg[e] = (r0, t0);
            _lastTip[e] = t0;
        }
    }

    /// <summary>The active window's hit test and hit-list pruning for one frame.</summary>
    public void SweepWindow(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, AttackDefinition atk)
    {
        _touched.Clear();
        Sweep(e, ref a, w, atk);
        if (a.HitThisSwing != null) CombatRules.ForgetUntouched(a.HitThisSwing, _touched);
    }

    /// <summary>
    /// The active window's hit test. An attack with animation overrides sweeps its striking limb: from the shoulder (or
    /// hip) out to the hand (or foot) plus the weapon's length past the hand, and along the arc the tip travelled since the
    /// last frame, with the limb placed where the strike pose has it at this point of the active window. An attack without
    /// overrides (or a rig without that limb) falls back to a straight cast in front of the chest at the attack's height.
    /// </summary>
    private void Sweep(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, AttackDefinition atk)
    {
        var t = e.Get<TransformComponent>();
        Vector3 facing = CombatRules.Facing(t);
        var cfg = Config(e);

        // A strike pose: every limb it stores lands the blow.
        if (w.Kind == WeaponKind.Unarmed && SweepPoseStrike(e, ref a, w, atk, facing)) return;

        var striking = CombatRules.PhysicalLimb(e, atk.Limb);
        bool hasLiveLimb = TryStrikingCapsule(e, striking, out var root, out var tip)
            || CombatRules.LiveLimb(e, AttackAnimationSystem.RootBone(striking), AttackAnimationSystem.EffectorBone(striking), out root, out tip)
            || _attackAnim.TryStrikeLimb(e, atk, a, out root, out tip);

        if (hasLiveLimb)
        {
            Vector3 limb = (tip - root).ToFloat();
            float limbLength = limb.Length();
            Vector3 dir = limbLength > 1e-3f ? limb / limbLength : facing;
            var tipOut = tip + (dir * _reach.WeaponLength(e, w, striking)).ToDouble();
            float? bladeSweepRadius = null;
            bool drawnBlade = false;
            // A weapon in the hand strikes with its real live 3D HitShapes / blade capsule (continuous sub-stepped collider sweep!).
            if (w.Kind != WeaponKind.Unarmed && atk.Limb is AttackLimb.HandL or AttackLimb.HandR
                && _blades.TryBladeSegment(e, out var bladeGrip, out var bladeTip, out float bladeRadius, out bool bladeLeft) && bladeLeft == CombatRules.LeftLimb(striking))
            {
                root = bladeGrip;
                tipOut = bladeTip;
                drawnBlade = true;
                if (Proto.TryIndex<WeaponDefinitionPrototype>(w.ID) is { } wdef)
                {
                    for (int hi = 0; hi < wdef.HitShapes.Count; hi++)
                        if (!wdef.HitShapes[hi].IsPoint) { bladeSweepRadius = MathF.Max(cfg.MinBladeRadius, bladeRadius); break; }
                }
            }
            if (_lastTip.TryGetValue(e, out var prev) && _dt > 1e-4f)
                _tipVelocity[e] = ((tipOut - prev) / _dt).ToFloat();
            else
                _tipVelocity.Remove(e);

            // Drawn weapons with authored HitShapes sweep every capsule continuously across 4 sub-steps (zero tunneling!).
            if (drawnBlade)
            {
                var shapes = _blades.HitShapesOf(e);
                if (shapes.Count > 0)
                {
                    _lastTip[e] = tipOut;
                    SweepExtraShapes(e, ref a, w, atk, facing, shapes, skipMain: false);
                    return;
                }
            }

            // Continuous sub-stepped capsule collider sweep for unarmed limbs (and blades without authored HitShapes).
            bool hit = false;
            if (_lastLimbSeg.TryGetValue(e, out var prevSeg))
            {
                const int subSteps = 3;
                for (int s = 1; s <= subSteps; s++)
                {
                    double alpha = s / (double)subSteps;
                    var segA = Vector3D.Lerp(prevSeg.Root, root, alpha);
                    var segB = Vector3D.Lerp(prevSeg.Tip, tipOut, alpha);
                    if (Cast(e, ref a, w, atk, segA, segB, facing, cfg, bladeSweepRadius))
                        hit = true;
                }
            }
            else
            {
                hit = Cast(e, ref a, w, atk, root, tipOut, facing, cfg, bladeSweepRadius);
            }
            if (!hit && !drawnBlade && _lastTip.TryGetValue(e, out var last))
                Cast(e, ref a, w, atk, last, tipOut, facing, cfg, bladeSweepRadius);
            _lastLimbSeg[e] = (root, tipOut);
            _lastTip[e] = tipOut;
            if (drawnBlade) SweepExtraShapes(e, ref a, w, atk, facing, null);
            return;
        }

        _tipVelocity.Remove(e);
        var origin = t.Position + (CombatRules.Up(t) * CombatRules.HeightOf(atk.Height) - facing * cfg.FallbackCastBack).ToDouble();
        Cast(e, ref a, w, atk, origin, origin + (facing * (w.Reach + cfg.FallbackReachPadding)).ToDouble(), facing, cfg);
    }

    /// <summary>Exact anatomical collider capsule (proximal -> distal bone) for each striking limb.</summary>
    private static bool TryStrikingCapsule(Entity e, AttackLimb limb, out Vector3D<double> a, out Vector3D<double> b)
    {
        (string rootBone, string tipBone) = limb switch
        {
            AttackLimb.HandL => ("forearm.L", "hand.L"),
            AttackLimb.HandR => ("forearm.R", "hand.R"),
            AttackLimb.ElbowL => ("upper_arm.L", "forearm.L"),
            AttackLimb.ElbowR => ("upper_arm.R", "forearm.R"),
            AttackLimb.KneeL => ("thigh.L", "shin.L"),
            AttackLimb.KneeR => ("thigh.R", "shin.R"),
            AttackLimb.FootL => ("shin.L", "foot.L"),
            AttackLimb.FootR => ("shin.R", "foot.R"),
            _ => ("forearm.R", "hand.R"),
        };
        return CombatRules.LiveLimb(e, rootBone, tipBone, out a, out b);
    }

    private void SweepExtraShapes(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, AttackDefinition atk, Vector3 facing, List<BladeGeometrySystem.WorldHitShape>? precomputed, bool skipMain = true)
    {
        var cfg = Config(e);
        var shapes = precomputed ?? _blades.HitShapesOf(e);
        bool mainSkipped = false;
        foreach (var sh in shapes)
        {
            bool capsule = (sh.B - sh.A).LengthSquared > 1e-6;
            if (skipMain && capsule && !mainSkipped) { mainSkipped = true; continue; }
            var tip = sh.B;
            var key = (e, sh.Name);
            float rad = MathF.Max(cfg.ExtraShapeMinRadius, sh.Radius);
            if (capsule)
            {
                // Continuous sub-stepped capsule ribbon from previous frame's blade edge to current frame's blade edge!
                if (_lastShapeSeg.TryGetValue(key, out var prevSeg))
                {
                    const int subSteps = 4;
                    for (int s = 1; s <= subSteps; s++)
                    {
                        double alpha = s / (double)subSteps;
                        var subA = Vector3D.Lerp(prevSeg.A, sh.A, alpha);
                        var subB = Vector3D.Lerp(prevSeg.B, tip, alpha);
                        Cast(e, ref a, w, atk, subA, subB, facing, cfg, rad, sh.Damage);
                    }
                }
                else
                {
                    Cast(e, ref a, w, atk, sh.A, tip, facing, cfg, rad, sh.Damage);
                }
                _lastShapeSeg[key] = (sh.A, tip);
            }
            else
            {
                if (_lastShapePos.TryGetValue(key, out var prev))
                    Cast(e, ref a, w, atk, prev, tip, facing, cfg, rad, sh.Damage);
                _lastShapePos[key] = tip;
            }
        }
    }

    private bool Cast(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, AttackDefinition atk, Vector3D<double> from, Vector3D<double> to, Vector3 facing,
        MeleeSweepConfigComponent cfg, float? radiusOverride = null, DamageType? damageOverride = null)
    {
        Vector3 seg = (to - from).ToFloat();
        float length = seg.Length();
        var eye = Asswipe.Client.Context.RenderFrameContext.Eye;
        bool recordDebug = eye == default || (from - eye).LengthSquared <= 20.0 * 20.0;
        if (recordDebug)
        {
            if (LastSweeps.Count > cfg.MaxSweepRecords) LastSweeps.RemoveAt(0);
            LastSweeps.Add((from, to));
        }
        float baseRadius = BaseSweepRadius(e, w);
        float radius = w.Kind != WeaponKind.Unarmed ? baseRadius
            : atk.Limb is AttackLimb.FootL or AttackLimb.FootR ? baseRadius * cfg.FootRadiusScale
            : atk.Limb is AttackLimb.KneeL or AttackLimb.KneeR or AttackLimb.ElbowL or AttackLimb.ElbowR ? baseRadius * cfg.LimbRadiusScale : baseRadius;
        if (radiusOverride is float ro) radius = ro;
        SweepRecord? record = null;
        if (recordDebug)
        {
            record = new SweepRecord { From = from, To = to, Radius = radius, Time = SweepClock };
            if (RecentSweeps.Count > cfg.MaxSweepRecords) RecentSweeps.RemoveAt(0);
            RecentSweeps.Add(record);
        }
        if (length < 1e-3f) return false;
        bool bodyHit = _damage.Raycast(from, seg / length, length, out var hit, e, radius);
        // A guard's weapon is in the way before the body behind it: the blow meets the blade first.
        bool onBlade = _bladeContact.TryBladeContact(e, _entities, from, to, radius, bodyHit ? hit.Distance : float.MaxValue, out var bladeHit);
        if (onBlade) { hit = bladeHit; bodyHit = true; }
        _parry.BladeContact = onBlade;
        if (!bodyHit) return false;
        if (record != null) record.Hit = true;
        // Bare-handed, an opponent's arms only stop the blow when they guard: otherwise the fist goes past the hands held
        // up in the stance (they are in the way at any fighting distance) to the head or body behind them.
        // A counter thrown at a limb goes for the arm itself.
        if (!onBlade && w.Kind == WeaponKind.Unarmed && CombatRules.IsArm(hit.Bone) && !StrikeContactSystem.Guarding(hit.Target) && !(a.Countering && a.AimOverride != null)
            && !_damage.Raycast(from, seg / length, length, out hit, e, radius, CombatRules.IsBody)) return false;
        _touched.Add(hit.Target);
        a.HitThisSwing ??= new List<Entity>();
        if (a.HitThisSwing.Contains(hit.Target)) return true;
        a.HitThisSwing.Add(hit.Target);
        var connected = new StrikeConnectedEvent(hit.Target);
        EventBus.Raise(e, ref connected);
        // A blade crossing is handled by the parry response, never a hand planted on a body.
        if (!onBlade) _contact.Record(e, hit, to, facing);

        float massScale = a.HeavyAttack ? 1.6f : 1f;
        // Strength puts more mass behind the blow, agility more speed into it (square roots: a superhuman hits hard, not
        // like a truck).
        massScale *= MathF.Sqrt(AttributesComponent.StrengthOf(e)) * MathF.Max(0f, w.StrikeMassScale);
        float speedScale = MathF.Sqrt(AttributesComponent.AgilityOf(e)) * MathF.Max(cfg.MinLimbSpeedScale, NerveComponent.LimbSpeedScaleOf(e));
        var zone = damageOverride switch
        {
            DamageType.Blunt => ZoneKind.Bludgeon,
            DamageType.Arrow => ZoneKind.Point,
            DamageType.Blade => ZoneKind.Edge,
            _ => WeaponZones.StrikeZone(w, atk)
        };
        var input = DamageInput.Melee(damageOverride ?? w.DamageType, w.MassKg * massScale, w.SwingSpeed * atk.SpeedScale * speedScale, WeaponZones.DamageOf(zone) * atk.DamageScale * MathF.Max(0f, w.DamageMultiplier), w.Sharpness);
        input.Height = atk.Height;
        if (!damageOverride.HasValue) input.Harm = atk.Wound.IsValid ? atk.Wound : w.Wound;
        if (_tipVelocity.TryGetValue(e, out var motion)) input.Motion = motion;
        input = input.WithDirection(facing);
        if (w.Kind != WeaponKind.Unarmed && (!w.IsRanged || w.IsPoseGraph))
        {
            input.IsMelee = true; // Includes a piercing point on an otherwise edged weapon.
            float nominal = MathF.Max(cfg.MinNominalSpeed, w.SwingSpeed);
            float speed = _tipVelocity.ContainsKey(e)
                ? _impact.ClosingSpeed(hit, motion, facing, cfg.GlanceNormalShare)
                : input.VelocityMps;
            input.ApplySwingSpeed(speed, nominal, cfg.MaxWeaponSpeedRatio);
        }
        if (w.Kind == WeaponKind.Unarmed && w.DamageType is DamageType.Unarmed or DamageType.Blunt && cfg.UnarmedVelocityDamage)
        {
            // Claws and other natural weapons are weapons; fists and feet hit by how fast they meet the limb.
            bool hasTip = _tipVelocity.TryGetValue(e, out var tipVelocity);
            LastUnarmedImpact = _impact.ApplyUnarmedImpact(e, atk, hit, ref input, w, facing, tipVelocity, hasTip, cfg);
        }
        if (input.BaseDamage > 0f) input.AddDamage(_weaponry.ModifiersOf(e).Damage);
        // A blow that meets a guard is parried (or softly blocked) on its own: ParrySystem.
        if (_parry.TryParry(e, ref a, w, atk, hit, input, to)) return true;

        // Wire the Attack vs. Defense roll outcome directly into contact impact so rolls genuinely decide exchanges:
        if (a.StrikeRolled && a.StrikeDefender == hit.Target)
        {
            if (a.StrikeOutcome == RollOutcome.AttackerFumble)
            {
                // Fumbled swing fails to land cleanly.
                return true;
            }
            if (!a.StrikeLands && CloseQuarters.Able(hit.Target))
            {
                // Defender won the defense roll: even without a full weapon parry, the blow is glanced/deflected (25% graze, low impulse).
                input.BaseDamage *= 0.25f;
                input.MassKg *= 0.35f;
            }
            else if (a.StrikeLands)
            {
                // Attacker won the roll: margin scales damage and stagger/stumble impulse; crits hit decisively harder.
                float marginScale = a.StrikeOutcome == RollOutcome.CriticalHit
                    ? 1.65f
                    : 1.0f + Math.Clamp(a.StrikeMargin / 40f, 0f, 0.45f);
                input.BaseDamage *= marginScale;
                input.MassKg *= 1f + (marginScale - 1f) * 0.6f;
            }
        }

        _damage.ApplyHit(hit, input, e);
        return true;
    }

    /// <summary>The active window's hit test of a strike pose: every limb it stores is swept (true: handled).</summary>
    private bool SweepPoseStrike(Entity e, ref CombatActionComponent a, CombatWeaponPrototype w, AttackDefinition atk, Vector3 facing)
    {
        var strike = _poses.PoseStrikeOf(atk, e);
        if (strike == null || atk.HasChain) return false;
        LastStrikeBones.Clear();
        bool any = false;
        var cfg = Config(e);
        foreach (var limb in strike.Effectors)
        {
            if (!CombatRules.LiveLimb(e, AttackAnimationSystem.StrikeRootBone(limb.Bone), limb.Bone, out var root, out var tip)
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
            else root = root + (tip - root) * cfg.PoseRootMidShare;
            var key = (e, limb.Bone);
            if (_lastBoneTip.TryGetValue(key, out var prev) && _dt > 1e-4f) _tipVelocity[e] = ((tip - prev) / _dt).ToFloat();
            bool hit = Cast(e, ref a, w, atk, root, tip, facing, cfg, BoneSweepRadius(e, w, limb.Bone));
            if (!hit && _lastBoneTip.TryGetValue(key, out var last)) Cast(e, ref a, w, atk, last, tip, facing, cfg, BoneSweepRadius(e, w, limb.Bone));
            _lastBoneTip[key] = tip;
        }
        return any;
    }
}
