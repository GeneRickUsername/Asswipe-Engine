using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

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

