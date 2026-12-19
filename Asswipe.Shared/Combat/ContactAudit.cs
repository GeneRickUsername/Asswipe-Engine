using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>
/// The server's check of a contact a client reports. It does not simulate anything (the server has no animation or weapon
/// dynamics): it checks the numbers against the shared formulas and the weapons' stats (<see cref="Check"/>), and, when both
/// sides of a fight are clients, that their two reports roughly agree (<see cref="Agree"/>).
/// </summary>
public static class ContactAudit
{
    /// <summary>How far above the weapon's own swing speed and strike mass a fighter may bring them (agility and strength
    /// scale them by a square root, a heavy blow adds more, a lunge more).</summary>
    public const float SpeedSlack = 4f, MassSlack = 6f;
    /// <summary>Relative slack on the impulse (frame timing and float noise), and the most a parry may displace a tip (m).</summary>
    public const float ImpulseSlack = 0.2f, PeakSlack = 0.05f;
    public const float MaxPeak = 0.4f;

    public static ContactFault Check(in ParryContactMessage m, CombatWeaponPrototype? attacker)
    {
        float sum = m.Quality + m.Impulse + m.ClosingSpeed + m.AttackerMass + m.DefenderMass + m.Peak;
        if (!float.IsFinite(sum) || m.Quality < 0f || m.Quality > 1f || m.Impulse < 0f || m.ClosingSpeed < 0f || m.AttackerMass <= 0f || m.DefenderMass <= 0f || m.Peak < 0f)
            return ContactFault.Malformed;
        if (m.Parried != (m.Quality >= ParryMath.ParryThreshold)) return ContactFault.Verdict;
        if (attacker != null && (m.ClosingSpeed > MathF.Max(1f, attacker.SwingSpeed) * SpeedSlack || m.AttackerMass > MathF.Max(0.5f, attacker.MassKg) * MassSlack))
            return ContactFault.Speed;
        float meff = m.AttackerMass * m.DefenderMass / (m.AttackerMass + m.DefenderMass);
        float expected = (1f + ParryMath.DefaultRestitution) * meff * MathF.Max(0.5f, m.ClosingSpeed) * m.Quality;
        if (MathF.Abs(m.Impulse - expected) > expected * ImpulseSlack + 0.05f) return ContactFault.Impulse;
        if (m.Peak > MaxPeak + PeakSlack) return ContactFault.Peak;
        return ContactFault.None;
    }

    /// <summary>Whether two clients' reports of the same contact agree (same fighters, zones and verdict, near numbers).</summary>
    public static bool Agree(in ParryContactMessage a, in ParryContactMessage b)
    {
        if (a.AttackerNetId != b.AttackerNetId || a.DefenderNetId != b.DefenderNetId) return false;
        if (a.AttackerZone != b.AttackerZone || a.DefenderZone != b.DefenderZone) return false;
        if (MathF.Abs(a.Quality - b.Quality) > 0.25f) return false;
        if (a.Parried != b.Parried && MathF.Abs(a.Quality - ParryMath.ParryThreshold) > 0.15f) return false;
        return MathF.Abs(a.Impulse - b.Impulse) <= MathF.Max(a.Impulse, b.Impulse) * 0.35f + 1f;
    }
}


