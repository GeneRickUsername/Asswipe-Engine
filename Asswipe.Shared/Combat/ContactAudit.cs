using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>Why a reported contact was rejected (<see cref="ContactAudit.Check"/>).</summary>
public enum ContactFault : byte
{
    None = 0,
    /// <summary>A number is not finite, or outside what the maths can give.</summary>
    Malformed,
    /// <summary>Quality and the parried flag disagree.</summary>
    Verdict,
    /// <summary>Closing speed or mass beyond what the weapon (and its wielder) can bring.</summary>
    Speed,
    /// <summary>The impulse is not what the masses, the speed and the quality make.</summary>
    Impulse,
    /// <summary>The knock displaces the tip further than the parry ever may.</summary>
    Peak,
}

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

/// <summary>What the ledger made of one report.</summary>
public enum ContactVerdict : byte
{
    /// <summary>Plausible, and no second report yet to compare with.</summary>
    Pending = 0,
    /// <summary>Plausible and the other side's report agrees.</summary>
    Agreed,
    /// <summary>The numbers are impossible for the weapons (<see cref="ContactFault"/>).</summary>
    Implausible,
    /// <summary>The other side reported it differently.</summary>
    Disagreed,
}

/// <summary>
/// The server's book of reported contacts: checks each against the weapons, pairs the two sides' reports when both are
/// clients, and counts per client how often it was impossible or disagreed with by the other side. A client is
/// <see cref="Suspect"/> when most of its contacts fail (at least <see cref="MinSamples"/> of them); one off number is noise.
/// Reports with no second side (an AI opponent) are checked on their own.
/// </summary>
public sealed class ContactLedger
{
    public const int MinSamples = 6;
    public const float SuspectShare = 0.5f;
    /// <summary>Seconds in which two clients' reports are of the same contact, and how long a lone report waits for one.</summary>
    public const double PairWindow = 0.5, WaitFor = 2.0;

    public sealed class Tally
    {
        public int Contacts, Agreed, Implausible, Disagreed, Unpaired;
        public ContactFault LastFault;
        public int Failed => Implausible + Disagreed;
    }

    private readonly record struct Pending(int Peer, double Time, ParryContactMessage Message);
    private readonly List<Pending> _pending = new();
    private readonly Dictionary<int, Tally> _tallies = new();

    public Tally TallyOf(int peer)
    {
        if (!_tallies.TryGetValue(peer, out var t)) _tallies[peer] = t = new Tally();
        return t;
    }

    public bool Suspect(int peer) => _tallies.TryGetValue(peer, out var t) && t.Contacts >= MinSamples && t.Failed > t.Contacts * SuspectShare;

    /// <summary>One report from client <paramref name="peer"/> at server time <paramref name="now"/> (seconds).
    /// <paramref name="attacker"/> is the attacker's weapon, when known.</summary>
    public ContactVerdict Submit(int peer, in ParryContactMessage m, double now, CombatWeaponPrototype? attacker)
    {
        Sweep(now);
        var tally = TallyOf(peer);
        tally.Contacts++;
        var fault = ContactAudit.Check(m, attacker);
        if (fault != ContactFault.None) { tally.Implausible++; tally.LastFault = fault; return ContactVerdict.Implausible; }
        // The other side's report of the same contact.
        for (int i = 0; i < _pending.Count; i++)
        {
            var p = _pending[i];
            if (p.Peer == peer || p.Message.AttackerNetId != m.AttackerNetId || p.Message.DefenderNetId != m.DefenderNetId || Math.Abs(now - p.Time) > PairWindow) continue;
            _pending.RemoveAt(i);
            bool agree = ContactAudit.Agree(p.Message, m);
            var other = TallyOf(p.Peer);
            if (agree) { tally.Agreed++; other.Agreed++; return ContactVerdict.Agreed; }
            tally.Disagreed++; other.Disagreed++;
            return ContactVerdict.Disagreed;
        }
        _pending.Add(new Pending(peer, now, m));
        return ContactVerdict.Pending;
    }

    /// <summary>Drops reports that waited too long for the other side (no second client: they stand on the plausibility check).</summary>
    public void Sweep(double now)
    {
        for (int i = _pending.Count - 1; i >= 0; i--)
            if (now - _pending[i].Time > WaitFor) { TallyOf(_pending[i].Peer).Unpaired++; _pending.RemoveAt(i); }
    }

    public void Forget(int peer)
    {
        _tallies.Remove(peer);
        _pending.RemoveAll(p => p.Peer == peer);
    }
}
