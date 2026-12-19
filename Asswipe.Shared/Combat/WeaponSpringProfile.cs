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
            // x(t) = v/Ï‰_d Â· e^(âˆ’Î¶Ï‰t) Â· sin(Ï‰_d t), largest where tan(Ï‰_d t) = Ï‰_d/(Î¶Ï‰): there sin(Ï‰_d t) = s.
            return MathF.Exp(-Zeta / s * MathF.Atan2(s, Zeta)) / w;
        }
    }
}

