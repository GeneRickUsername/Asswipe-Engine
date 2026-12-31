using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>The maths of a parry: how good it was, and the one velocity kick it gives the attacker's weapon.</summary>
public static class ParryMath
{
    /// <summary>Only motion into the contact contributes to recoil. Sweep normals can face either way.</summary>
    public static bool TryContact(Vector3 blow, Vector3 normal, out Vector3 recoil, out float incidence)
    {
        recoil = default;
        incidence = 0f;
        if (!float.IsFinite(normal.LengthSquared()) || !float.IsFinite(blow.LengthSquared())
            || normal.LengthSquared() <= 1e-8f || blow.LengthSquared() <= 1e-8f) return false;
        recoil = Vector3.Normalize(normal);
        float dot = Vector3.Dot(Vector3.Normalize(blow), recoil);
        if (dot > 0f) recoil = -recoil;
        incidence = MathF.Min(1f, MathF.Abs(dot));
        return true;
    }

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
    /// masses at the closing speed, scaled by the quality: <c>J = (1 + e) Â· mâ‚mâ‚‚/(mâ‚ + mâ‚‚) Â· v Â· q</c>. The attacker's
    /// weapon gets <c>J/mâ‚</c> as a velocity kick along <paramref name="direction"/>, sized so its tip is never displaced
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

