using System.Numerics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>
/// The second-order dynamics of one weapon (or fist): how fast it comes back on line after a knock
/// (<see cref="F"/>, Hz), how much it wobbles (<see cref="Zeta"/>) and how it answers the motion of the pose that drives it
/// (<see cref="R"/>: a small negative value dips against the motion, which reads as anticipation).
/// </summary>
public readonly record struct WeaponSpringProfile(float F, float Zeta, float R)
{
    /// <summary>
    /// The profile of a weapon: its authored values (<see cref="CombatWeaponPrototype.SpringFrequency"/> and friends; 0 =
    /// derived) or, derived, a frequency that falls with the square root of the striking mass (about 4.5 Hz at the sword's
    /// 1.5 kg), scaled by the arm's strength. Heavy weapons come back slowly, which is the opening a parry leaves.
    /// </summary>
    public static WeaponSpringProfile Of(CombatWeaponPrototype w, float strength = 1f)
    {
        float f = w.SpringFrequency > 0f ? w.SpringFrequency : Math.Clamp(4.5f * MathF.Sqrt(1.5f / MathF.Max(0.2f, w.MassKg)), 2f, 8f);
        float z = w.SpringDamping > 0f ? w.SpringDamping : 0.7f;
        // Strength is a factor around 1 (a weak or hurt arm brings the weapon back slower).
        f *= MathF.Sqrt(Math.Clamp(strength, 0.25f, 2f));
        return new WeaponSpringProfile(f, z, w.SpringResponse);
    }

    /// <summary>The biggest displacement (m) a velocity kick of 1 m/s makes before the spring brings the weapon back.</summary>
    public readonly float PeakPerSpeed
    {
        get
        {
            float w = 2f * MathF.PI * F;
            if (Zeta >= 1f) return 1f / (w * MathF.E);
            float s = MathF.Sqrt(1f - Zeta * Zeta);
            // x(t) = v/ω_d · e^(−ζωt) · sin(ω_d t), largest where tan(ω_d t) = ω_d/(ζω): there sin(ω_d t) = s.
            return MathF.Exp(-Zeta / s * MathF.Atan2(s, Zeta)) / w;
        }
    }
}

/// <summary>
/// How far a weapon is displaced from the pose that drives it, as a second-order system (<see cref="SecondOrderDynamics"/>:
/// stable at any step, so a dipped frame rate or a hard knock cannot blow it up). The animation adds <see cref="Value"/>
/// to the weapon's tip; a parry puts one velocity kick into it (<see cref="Kick"/>) and the spring does the rest. At rest
/// it is exactly zero, so a weapon nobody touched moves as it always did.
/// </summary>
public struct WeaponOffset
{
    private SecondOrderDynamics _spring;
    private bool _live;
    private WeaponSpringProfile _profile;

    /// <summary>Distance (m) the tip is within to count as back on line, and the speed (m/s) it is within to count as still.</summary>
    public const float OnLineDistance = 0.08f;
    public const float OnLineSpeed = 0.5f;
    /// <summary>The longest step (s) the spring takes in one go. The stable update of <see cref="SecondOrderDynamics"/> never blows
    /// up, but at a big step it also stops being the same system (the knock grows with the frame time). Longer frames are
    /// stepped in several, so the knock and the recovery do not depend on the frame rate.</summary>
    public const float MaxSubstep = 1f / 120f;

    /// <summary>The tip's displacement from the pose (m).</summary>
    public readonly Vector3 Value => _live ? _spring.Value : Vector3.Zero;
    public readonly Vector3 Velocity => _live ? _spring.Velocity : Vector3.Zero;
    public readonly WeaponSpringProfile Profile => _profile;

    /// <summary>The weapon is back on its line and still: it can start its next strike.</summary>
    public readonly bool OnLine => !_live || (_spring.Value.Length() < OnLineDistance && _spring.Velocity.Length() < OnLineSpeed);

    /// <summary>Tunes the spring. Unchanged values keep the state; new ones restart it where the tip is.</summary>
    public void Tune(WeaponSpringProfile profile)
    {
        if (_live && _profile == profile) return;
        Vector3 at = _live ? _spring.Value : Vector3.Zero, v = _live ? _spring.Velocity : Vector3.Zero;
        _profile = profile;
        _spring = new SecondOrderDynamics(profile.F, profile.Zeta, profile.R, Vector3.Zero);
        _live = true;
        if (at != Vector3.Zero || v != Vector3.Zero)
        {
            _spring.Reset(at);
            _spring.Kick(v);
        }
    }

    /// <summary>One velocity kick (m/s): the whole of a parry's push.</summary>
    public void Kick(Vector3 deltaV)
    {
        if (!_live) return;
        _spring.Kick(deltaV);
    }

    /// <summary>
    /// Steps by <paramref name="dt"/>. The target is the pose itself (no offset); <paramref name="poseVelocity"/> is how
    /// the pose's tip is moving, which the response <see cref="WeaponSpringProfile.R"/> reacts to.
    /// </summary>
    public void Step(float dt, Vector3 poseVelocity)
    {
        if (!_live || dt <= 0f) return;
        int steps = Math.Clamp((int)MathF.Ceiling(dt / MaxSubstep), 1, 256);
        float h = dt / steps;
        for (int i = 0; i < steps; i++) _spring.Update(h, Vector3.Zero, poseVelocity);
        // At rest to the last digit: it must not hum around zero for ever.
        if (_spring.Value.LengthSquared() < 1e-8f && _spring.Velocity.LengthSquared() < 1e-6f) _spring.Reset(Vector3.Zero);
    }

    public void Clear()
    {
        if (_live) _spring.Reset(Vector3.Zero);
    }
}

/// <summary>What a parry did to the two weapons (<see cref="ParryMath.Exchange"/>).</summary>
public struct ParryResult
{
    /// <summary>How well the parry went (0..1): timing, placement and strength together.</summary>
    public float Quality;
    /// <summary>Whether it is a parry (the blow is turned and the attacker knocked off its line) and not a soft block.</summary>
    public bool Parried;
    /// <summary>The contact impulse (N·s), the velocity kick for the attacker's weapon and for the defender's (m/s).</summary>
    public float Impulse;
    public Vector3 AttackerKick, DefenderKick;
    /// <summary>The most the attacker's tip will be displaced (m) before its spring brings it back.</summary>
    public float Peak;
    /// <summary>Share of the blow's damage that still lands (0 for a parry).</summary>
    public float Through;
}

/// <summary>The maths of a parry: how good it was, and the one velocity kick it gives the attacker's weapon.</summary>
public static class ParryMath
{
    /// <summary>Restitution of a parry unless tuned (low: a knock, not a bounce); the server's contact check assumes it.</summary>
    public const float DefaultRestitution = 0.2f;
    /// <summary>Quality at or above which a contact is a parry; below it a soft block.</summary>
    public const float ParryThreshold = 0.6f;
    /// <summary>Quality of a guard that was already up and still when the blow reached it (early).</summary>
    public const float EarlyQuality = 0.35f;

    /// <summary>
    /// Timing of a guard limb meeting a blow: <paramref name="weight"/> is how far in it is (0..1), <paramref name="velocity"/>
    /// how fast it is still going in. Under <paramref name="meetRaise"/> it has not got there (0: the blow lands). On its way
    /// in, from about halfway, it is intercepting (1). Up and still it is early: a guard, not a parry.
    /// </summary>
    public static float Timing(float weight, float velocity, float meetRaise)
    {
        if (weight < meetRaise) return 0f;
        bool settled = weight >= 0.95f && MathF.Abs(velocity) < 0.3f;
        if (settled) return EarlyQuality;
        float t = Math.Clamp((weight - meetRaise) / MathF.Max(1e-3f, 0.45f - meetRaise), 0f, 1f);
        t = t * t * (3f - 2f * t);
        return EarlyQuality + (1f - EarlyQuality) * t;
    }

    /// <summary>The attacker against the defender's strength: 1 when the defender is at least as strong, less as the
    /// attacker drives harder (the blow carries through).</summary>
    public static float StrengthFactor(float attack, float hold)
    {
        float r = attack / MathF.Max(1e-3f, hold);
        return Math.Clamp(2f / (1f + r), 0.3f, 1f);
    }

    /// <summary>The direction a block pushes a blow's weapon: the way its pose says, with a little back along the blow.</summary>
    public static Vector3 KickDirection(ParryDeflect hint, Vector3 blowDirection, Vector3 side, Vector3 up)
    {
        Vector3 d = hint switch
        {
            ParryDeflect.Up => up,
            ParryDeflect.Down => -up,
            ParryDeflect.Around => Vector3.Normalize(side + (blowDirection.LengthSquared() > 1e-8f ? Vector3.Normalize(blowDirection) : Vector3.Zero) * 0.5f),
            _ => side,
        };
        Vector3 back = blowDirection.LengthSquared() > 1e-8f ? -Vector3.Normalize(blowDirection) : Vector3.Zero;
        Vector3 k = d * 0.9f + back * 0.1f;
        return k.LengthSquared() > 1e-8f ? Vector3.Normalize(k) : side;
    }

    /// <summary>
    /// The exchange when the defender's guard meets the attacker's weapon. A partly elastic collision of the two effective
    /// masses at the closing speed, scaled by the quality: <c>J = (1 + e) · m₁m₂/(m₁ + m₂) · v · q</c>. The attacker's
    /// weapon gets <c>J/m₁</c> as a velocity kick along <paramref name="direction"/>, sized so its tip is never displaced
    /// more than <paramref name="maxPeak"/> (a knock, not a throw); the defender's weapon gets a smaller recoil.
    /// </summary>
    public static ParryResult Exchange(float attackerMass, float defenderMass, float closingSpeed, float quality, Vector3 direction,
        WeaponSpringProfile attackerSpring, WeaponSpringProfile defenderSpring, float restitution = DefaultRestitution, float kickScale = 1.5f,
        float maxPeak = 0.4f, float defenderShare = 0.4f)
    {
        var r = new ParryResult { Quality = Math.Clamp(quality, 0f, 1f) };
        r.Parried = r.Quality >= ParryThreshold;
        r.Through = r.Parried ? 0f : 1f - r.Quality;
        float ma = MathF.Max(0.05f, attackerMass), md = MathF.Max(0.05f, defenderMass);
        float meff = ma * md / (ma + md);
        r.Impulse = (1f + restitution) * meff * MathF.Max(0f, closingSpeed) * r.Quality;
        float dvA = r.Impulse / ma * kickScale;
        float peak = dvA * attackerSpring.PeakPerSpeed;
        if (peak > maxPeak && peak > 1e-6f) { dvA *= maxPeak / peak; peak = maxPeak; }
        r.Peak = peak;
        Vector3 dir = direction.LengthSquared() > 1e-8f ? Vector3.Normalize(direction) : Vector3.Zero;
        r.AttackerKick = dir * dvA;
        // The defender's weapon is thrown the other way a little (the push has to go somewhere), by its own spring.
        float dvD = r.Impulse / md * defenderShare;
        float peakD = dvD * defenderSpring.PeakPerSpeed;
        if (peakD > maxPeak * 0.5f && peakD > 1e-6f) dvD *= maxPeak * 0.5f / peakD;
        r.DefenderKick = -Vector3.Normalize(dir.LengthSquared() > 0f ? dir : Vector3.UnitX) * dvD;
        return r;
    }
}

/// <summary>What each side of a clash hurts (<see cref="ClashMath.Resolve"/>): damage (in damage units, before armor) to flesh,
/// and wear to the zones that are not flesh (reported only: items are indestructible for now).</summary>
public struct ClashResult
{
    public float AttackerCut, AttackerBlunt, DefenderCut, DefenderBlunt;
    public float AttackerWear, DefenderWear;
    /// <summary>The attacker's and defender's zones are flesh, and so take the damage above (else it goes into wear).</summary>
    public bool AttackerFlesh, DefenderFlesh;
}

/// <summary>Zone against zone: what a clash does to each side. Edges and points cut, flats and fists bludgeon; flesh has a
/// little natural armor against a bludgeon and none against a cut.</summary>
public static class ClashMath
{
    /// <summary>Damage per N·s of impulse for a cutting or piercing zone and for a bludgeoning one.</summary>
    public const float CutPerImpulse = 2f;
    public const float BluntPerImpulse = 1f;
    /// <summary>Share of a bludgeon flesh shrugs off (muscle, bone).</summary>
    public const float NaturalBluntArmor = 0.2f;
    /// <summary>Wear per N·s on a hard zone: an edge on an edge nicks both, a bludgeon on a thin edge hurts it more.</summary>
    public const float WearPerImpulse = 0.01f;

    public static bool Cuts(ZoneKind k) => k is ZoneKind.Edge or ZoneKind.Point;

    /// <summary>
    /// <paramref name="impulse"/> is the contact impulse. Each side takes what the other's zone does: a cut from an edge or
    /// point (scaled by its <paramref name="attackerSharp"/> or <paramref name="defenderSharp"/>, 0..1), a bludgeon from
    /// anything else, the bludgeon shrugged off a little by flesh. A zone that is not flesh takes wear instead.
    /// </summary>
    public static ClashResult Resolve(ZoneKind attacker, ZoneMaterial attackerMaterial, float attackerSharp,
        ZoneKind defender, ZoneMaterial defenderMaterial, float defenderSharp, float impulse)
    {
        var r = new ClashResult { AttackerFlesh = attackerMaterial == ZoneMaterial.Flesh, DefenderFlesh = defenderMaterial == ZoneMaterial.Flesh };
        float j = MathF.Max(0f, impulse);
        // What each does to the other.
        float toDefCut = Cuts(attacker) ? j * CutPerImpulse * Math.Clamp(attackerSharp, 0.2f, 1f) : 0f;
        float toDefBlunt = Cuts(attacker) ? 0f : j * BluntPerImpulse;
        float toAtkCut = Cuts(defender) ? j * CutPerImpulse * Math.Clamp(defenderSharp, 0.2f, 1f) : 0f;
        float toAtkBlunt = Cuts(defender) ? 0f : j * BluntPerImpulse;
        // Flesh is soft: a fist hardly marks the steel it hits.
        float onDefenderSoft = r.AttackerFlesh ? 0.1f : 1f, onAttackerSoft = r.DefenderFlesh ? 0.1f : 1f;
        if (r.DefenderFlesh) { r.DefenderCut = toDefCut; r.DefenderBlunt = toDefBlunt * (1f - NaturalBluntArmor); }
        else r.DefenderWear = (toDefCut * 0.25f + toDefBlunt) * WearPerImpulse * (defender == ZoneKind.Edge ? 2f : 1f) * onDefenderSoft;
        if (r.AttackerFlesh) { r.AttackerCut = toAtkCut; r.AttackerBlunt = toAtkBlunt * (1f - NaturalBluntArmor); }
        else r.AttackerWear = (toAtkCut * 0.25f + toAtkBlunt) * WearPerImpulse * (attacker == ZoneKind.Edge ? 2f : 1f) * onAttackerSoft;
        return r;
    }
}

/// <summary>Planning on a copy of a weapon's spring: how long it takes to come back on line.</summary>
public static class WeaponOffsetMath
{
    /// <summary>Seconds (steps of 1/60, at most 3) until the weapon is back on line after <paramref name="kick"/> is added to
    /// <paramref name="offset"/>; 0 when it already is.</summary>
    public static float TimeToLine(WeaponOffset offset, Vector3 kick)
    {
        offset.Kick(kick);
        if (offset.OnLine) return 0f;
        const float dt = 1f / 60f;
        for (int i = 1; i <= 180; i++)
        {
            offset.Step(dt, Vector3.Zero);
            if (offset.OnLine) return i * dt;
        }
        return 3f;
    }
}
