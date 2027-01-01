using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Where a defender's guard meets an incoming blow: predicts the blow's limb and weapon at the point of interception,
/// follows the live drawn blade along its motion, and smooths the meeting point the guard's limb is sent to. Tuned by
/// <see cref="DefenseConfigComponent"/>.
/// </summary>
public sealed class DefensePointSystem : EntitySystem
{
    [Dependency] private StrikeAimSystem _aim = default!;
    [Dependency] private CombatWeaponrySystem _weaponry = default!;
    [Dependency] private BladeGeometrySystem _blades = default!;
    [Dependency] private WeaponReachSystem _reach = default!;
    [Dependency] private MeleeSweepSystem _sweep = default!;
    [Dependency] private BladeContactSystem _contact = default!;

    private readonly Dictionary<Entity, Vector3D<double>> _defendPrev = new();
    private readonly Dictionary<Entity, (bool HavePath, Vector3D<double> Root, Vector3D<double> Tip)> _strikeCache = new();

    /// <summary>Clears per-frame strike prediction cache so an attacker's pose graph is blended at most once per frame.</summary>
    public void BeginFrame() => _strikeCache.Clear();

    /// <summary>
    /// The blow's path at the interception point: the striking limb's root and tip (with the attacker's blade along it),
    /// carried along the swing to where the guard meets it, and the blade's travel direction (zero when unknown).
    /// </summary>
    public (bool HavePath, Vector3D<double> Root, Vector3D<double> Tip, Vector3 TravelDir) PredictBlow(Entity attacker, AttackDefinition atk, DefenseConfigComponent cfg)
    {
        if (!_strikeCache.TryGetValue(attacker, out var cached))
        {
            bool hp = CombatRules.HasPoses(atk) ? _aim.PredictStrike(attacker, atk, out var r, out var t)
                : PredictTechnique(attacker, atk, out r, out t);
            cached = (hp, r, t);
            _strikeCache[attacker] = cached;
        }
        bool havePath = cached.HavePath;
        var root = cached.Root;
        var tip = cached.Tip;
        Vector3 travelDir = default;
        if (havePath)
        {
            var finalHand = tip;
            var attackerWeapon = _weaponry.CurrentWeapon(attacker);
            if (attackerWeapon != null && attackerWeapon.Kind != WeaponKind.Unarmed)
            {
                Vector3 limbDir = (tip - root).ToFloat();
                if (limbDir.LengthSquared() > 1e-6f)
                {
                    limbDir = Vector3.Normalize(limbDir);
                    Vector3 bladeDir = limbDir;
                    // The blade sits at an angle to the forearm in the hand: take that from how the sword is drawn now and carry it
                    // to the limb's direction at the end of the swing.
                    if (_blades.TryBladeSegment(attacker, out var drawnGrip, out var drawnTip, out _, out _)
                        && CombatRules.LiveLimb(attacker, AttackAnimationSystem.RootBone(CombatRules.PhysicalLimb(attacker, atk.Limb)),
                            AttackAnimationSystem.EffectorBone(CombatRules.PhysicalLimb(attacker, atk.Limb)), out var liveRoot, out var liveHandAt))
                    {
                        Vector3 liveLimb = (liveHandAt - liveRoot).ToFloat();
                        Vector3 drawn = (drawnTip - drawnGrip).ToFloat();
                        if (liveLimb.LengthSquared() > 1e-6f && drawn.LengthSquared() > 1e-6f)
                        {
                            Vector3 from0 = Vector3.Normalize(liveLimb), to0 = Vector3.Normalize(drawn);
                            Vector3 axis = Vector3.Cross(from0, to0);
                            float sin = axis.Length(), cos = Math.Clamp(Vector3.Dot(from0, to0), -1f, 1f);
                            if (sin > 1e-4f) bladeDir = Vector3.Transform(limbDir, Quaternion.CreateFromAxisAngle(axis / sin, MathF.Atan2(sin, cos)));
                        }
                    }
                    tip += (bladeDir * _reach.WeaponLength(attacker, attackerWeapon, CombatRules.PhysicalLimb(attacker, atk.Limb))).ToDouble();
                }
            }
            // Meet it on an intercept course, not at the end of the swing: the blow sweeps from where the weapon is now to where
            // it ends, and the guard goes to a point along the way (part way between the two, InterceptMid), so the blade is
            // there when the guard arrives instead of the guard waiting where the swing finishes.
            if (_blades.TryBladeSegment(attacker, out var liveGrip, out var liveTip, out _, out _))
            {
                float k = Math.Clamp(cfg.InterceptMid, 0f, 1f);
                Vector3 travel0 = (finalHand - liveGrip).ToFloat();
                if (travel0.LengthSquared() > 1e-4f) travelDir = Vector3.Normalize(travel0);
                root = Vector3D.Lerp(liveGrip, finalHand, k);
                tip = Vector3D.Lerp(liveTip, tip, k);
                // Once the blade is moving (the sweep has its speed), the drawn blade itself is the best guide: carry it a short way
                // along its own motion instead of rebuilding it from the pose, which does not know how the sword sits in the hand.
                if (CombatRules.CurrentAttackerActive(attacker) && _sweep.TryTipVelocity(attacker, out var bladeVel) && bladeVel.LengthSquared() > 1f)
                {
                    float ahead0 = Math.Clamp(cfg.BladeLookAhead, 0f, cfg.BladeLookAheadMax);
                    travelDir = Vector3.Normalize(bladeVel);
                    root = liveGrip + (bladeVel * (ahead0 * cfg.BladeGripAheadShare)).ToDouble();
                    tip = liveTip + (bladeVel * ahead0).ToDouble();
                }
            }
            else if (CombatRules.HasPoses(atk) && SkeletonHierarchy.BoneMap(attacker).TryGetValue(AttackAnimationSystem.EffectorBone(CombatRules.PhysicalLimb(attacker, atk.Limb)), out var liveBone) && SkeletonHierarchy.IsAlive(liveBone))
            {
                var liveHand = liveBone.Get<TransformComponent>().WorldMatrix.GetTranslation();
                tip = Vector3D.Lerp(liveHand, tip, Math.Clamp(cfg.InterceptMid, 0f, 1f));
            }
        }
        return (havePath, root, tip, travelDir);
    }

    /// <summary>A style technique's limb at full strike: from its live shoulder or hip out to the height it strikes at, an
    /// arm's length ahead of the attacker.</summary>
    private static bool PredictTechnique(Entity attacker, AttackDefinition atk, out Vector3D<double> root, out Vector3D<double> tip)
    {
        var limb = CombatRules.PhysicalLimb(attacker, atk.Limb);
        if (!CombatRules.LiveLimb(attacker, AttackAnimationSystem.RootBone(limb), AttackAnimationSystem.EffectorBone(limb), out root, out tip)) return false;
        var t = attacker.Get<TransformComponent>();
        float arm = WeaponReachSystem.ArmLengthOf(attacker);
        if (arm <= 0f) arm = WeaponReachSystem.Config(attacker).DefaultArmLength;
        tip = t.Position + (CombatRules.Up(t) * CombatRules.HeightOf(atk.Height) + CombatRules.Facing(t) * arm).ToDouble();
        return true;
    }

    /// <summary>
    /// The meeting point the guarding limb or weapon goes to: on the blow's line where it passes the block reach (or the
    /// blade cross window for an armed guard), with the crossed-blade direction for a weapon guard, smoothed against
    /// wobble in the prediction.
    /// </summary>
    public void Meet(Entity e, ref CombatActionComponent a, DefenseConfigComponent cfg, in TransformComponent me, Vector3 up, Vector3 ahead,
        Vector3 myLeft, float side, bool low, float height, bool havePath, Vector3D<double> root, Vector3D<double> tip, Vector3 travelDir, float dt, float error = 0f)
    {
        // Measured from this body.
        Vector3 meet = up * height + ahead * cfg.BlockReach + myLeft * (side * cfg.SideOffset);
        if (havePath)
        {
            Vector3 r0 = (root - me.Position).ToFloat(), r1 = (tip - me.Position).ToFloat();
            Vector3 seg = r1 - r0;
            Vector3 guardSpot = up * height + ahead * cfg.BlockReach;
            float len2 = seg.LengthSquared();
            // The blade meets it on the attacker's blade's outer part (the extreme end of the weapon), not near the hand.
            float u = len2 > 1e-6f ? Math.Clamp(Vector3.Dot(guardSpot - r0, seg) / len2, cfg.MeetOnBladeMin, 1f) : 1f;
            meet = r0 + seg * u;
            // Never past our own body or further out than a limb reaches.
            Vector3 rel = meet;
            float fwd = Vector3.Dot(rel, ahead);
            // A weapon crosses the blow out in front with the arm extended (the middle of the blade is the meeting point); bare
            // hands meet it close, forearm on forearm.
            float bladeReachLength = low ? 0f : _contact.GuardBladeLength(e);
            bool crossing = bladeReachLength > cfg.CrossingThreshold;
            float clamped = crossing ? Math.Clamp(fwd, cfg.BladeCrossNear, cfg.BladeCrossFar) : Math.Clamp(fwd, cfg.BareReachNear, cfg.BareReachFar);
            meet += ahead * (clamped - fwd);
            Vector3 prevBlade = a.DefendBlade;
            a.DefendBlade = default;
            if (crossing)
            {
                // The blade lies across the attacker's: the guard's own forward-and-up line, made perpendicular to the incoming
                // blade (a crossing at the middle, point toward the opponent, as the fencing plates show).
                Vector3 incoming = seg.LengthSquared() > 1e-6f ? Vector3.Normalize(seg) : ahead;
                // The blade stands up and out toward the opponent (tip toward them, never the other way), leaned sideways to the
                // side the blow comes from by the normal of the plane the attacker's blade sweeps through, so the two cross as an X
                // and the attacker's blade cannot slide past. The side comes from the blow (stable), not from the geometry, so the
                // blade never flips between frames.
                Vector3 crossDir = ahead * cfg.BladeCrossForward + up * cfg.BladeCrossUp;
                Vector3 lean = myLeft * side;
                if (travelDir.LengthSquared() > 0.5f)
                {
                    Vector3 planeNormal = Vector3.Cross(travelDir, incoming);
                    if (planeNormal.LengthSquared() > 1e-4f)
                    {
                        planeNormal = Vector3.Normalize(planeNormal);
                        lean = planeNormal * (Vector3.Dot(planeNormal, myLeft * side) >= 0f ? 1f : -1f);
                    }
                }
                crossDir += lean * cfg.BladeCrossSide;
                if (crossDir.LengthSquared() > 1e-6f)
                {
                    crossDir = Vector3.Normalize(crossDir);
                    // Smoothed, so a wobble in the prediction does not whip the blade about.
                    if (prevBlade.LengthSquared() > 0.5f && Vector3.Dot(prevBlade, crossDir) > 0f)
                        crossDir = Vector3.Normalize(Vector3.Lerp(prevBlade, crossDir, 1f - MathF.Exp(-cfg.BladeCrossSmoothRate * dt)));
                    a.DefendBlade = crossDir;
                }
            }
            float h = Vector3.Dot(rel, up);
            if (low && h < cfg.MinLowMeetHeight) meet += up * (cfg.MinLowMeetHeight - h);
        }
        // Commit too far outside on the guarding side, even as the live blade comes back inside.
        if (error > 0f) meet += myLeft * (side * cfg.MissDistance * error);
        // The meeting point is a smoothed target, not read fresh each frame: the attacker's aim and the pose it is predicted from
        // wobble as it winds up, and a limb chasing that wobble jumps. (No spring on it: the guard goes where the solver says.)
        a.DefendPoint = me.Position + meet.ToDouble();
        if (_defendPrev.TryGetValue(e, out var smoothFrom) && a.DefendWeight > cfg.SmoothMinWeight && (smoothFrom - a.DefendPoint).LengthSquared < cfg.SmoothMaxDistance * cfg.SmoothMaxDistance)
            a.DefendPoint = Vector3D.Lerp(smoothFrom, a.DefendPoint, 1f - MathF.Exp(-cfg.DefendPointFollow * (1f - 0.8f * error) * dt));
        _defendPrev[e] = a.DefendPoint;
    }
}
