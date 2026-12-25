using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Weapons;

/// <summary>
/// A weapon worked by an editor instead of a body: a firearm's <see cref="FirearmComponent"/> run through the real
/// <see cref="MechanismHandling"/> (or <see cref="FirearmMechanics"/> without working parts), a bow's string and arrow, a thrown
/// weapon's count, and a log of what each event did. The mouse can hold the trigger, and take a part or the string along.
/// </summary>
public sealed class WeaponActionSimulator
{
    public FirearmComponent Firearm;
    public bool ArrowNocked;
    public int ArrowsLoosed, Throws, Strikes;
    public readonly List<string> Log = new();
    public string LastEvent = string.Empty;
    private WeaponDefinitionPrototype? _def;

    public WeaponDefinitionPrototype? Definition => _def;
    public WeaponMechanism? Mechanism => _def?.Mechanism;
    /// <summary>The finger stays on the trigger.</summary>
    public bool TriggerHeld;
    /// <summary>The working part that is held, and where it is taken (m); -1 = none.</summary>
    public int HeldPart { get; private set; } = -1;
    private float _heldAt;
    private bool _pull, _stringHeld;
    public readonly BowString String = new();
    private readonly List<MechanismEvent> _events = new();

    public void Reset(WeaponDefinitionPrototype def)
    {
        _def = def;
        Firearm = new FirearmComponent();
        MechanismHandling.Initialize(ref Firearm, def);
        Firearm.Drawn = true;
        HeldPart = -1;
        TriggerHeld = _pull = _stringHeld = false;
        String.Hold(0f);
        ArrowNocked = false;
        ArrowsLoosed = Throws = Strikes = 0;
        Log.Clear();
        LastEvent = string.Empty;
    }

    /// <summary>Lets time pass: the parts move, and the string snaps back.</summary>
    public void Advance(float dt)
    {
        if (_def?.Bow is { } bow && !_stringHeld) String.Relax(bow, dt);
        if (Mechanism is not { } m || dt <= 0f) return;
        _events.Clear();
        if (HeldPart >= 0) MechanismSimulation.Run(m, ref Firearm, new MechanismHand(TriggerHeld, HeldPart, _heldAt), dt, _events);
        else MechanismHandling.Advance(ref Firearm, m, TriggerHeld, _pull, dt, _events);
        _pull = false;
        foreach (var e in _events) Note(e switch
        {
            MechanismEvent.Fired => "bang",
            MechanismEvent.Click => "click",
            MechanismEvent.CaseOut => "case out",
            MechanismEvent.RoundOut => "live round out",
            _ => "round fed"
        });
    }

    /// <summary>Takes a working part along to <paramref name="x"/> (m from home). Its springs and links go on working.</summary>
    public void Hold(int part, float x)
    {
        if (Mechanism is not { } m || part < 0 || part >= m.Parts.Count) return;
        if (Firearm.Busy) MechanismHandling.Cancel(ref Firearm, m);
        HeldPart = part;
        _heldAt = Math.Clamp(x, 0f, m.Parts[part].Travel);
    }

    /// <summary>Lets the part go. A magazine that was taken out is out, and one that was put back is in.</summary>
    public void LetGo()
    {
        if (Mechanism is { } m && HeldPart >= 0 && HeldPart == m.IndexOf(m.Magazine))
        {
            bool taken = _heldAt > m.Parts[HeldPart].Travel * 0.5f;
            if (m.HasCylinder) Firearm.MagazineInserted = !taken;
            else if (taken == Firearm.MagazineInserted)
            {
                if (taken) FirearmMechanics.Complete(ref Firearm, FirearmStep.EjectMagazine);
                else FirearmMechanics.Complete(ref Firearm, FirearmStep.InsertMagazine);
            }
            MechanismHandling.Settle(ref Firearm, m);
            Note(taken ? "magazine out" : "magazine in");
        }
        HeldPart = -1;
    }

    /// <summary>Pulls the string back to <paramref name="pull"/> metres; an arrow comes with it.</summary>
    public void HoldString(float pull)
    {
        _stringHeld = true;
        ArrowNocked = true;
        String.Hold(Math.Clamp(pull, 0f, _def?.Function.DrawLength ?? 0f));
    }

    /// <summary>Lets the string go. The arrow leaves when it was back far enough to throw it.</summary>
    public void Loose()
    {
        if (_stringHeld && ArrowNocked && String.Pull > (_def?.Function.DrawLength ?? 0f) * 0.25f) Apply("Loose");
        _stringHeld = false;
    }

    private void Note(string what)
    {
        LastEvent = what;
        Log.Add(what);
        if (Log.Count > 8) Log.RemoveAt(0);
    }

    /// <summary>Runs one event (a FirearmStep name, TriggerPull, Nock, Loose, Release, Strike, or a custom tag) and logs what happened.</summary>
    public string Apply(string ev)
    {
        if (string.IsNullOrWhiteSpace(ev)) return string.Empty;
        string result;
        if (string.Equals(ev, "TriggerPull", StringComparison.OrdinalIgnoreCase) || string.Equals(ev, "Fire", StringComparison.OrdinalIgnoreCase))
        {
            if (Mechanism is { } gun)
            {
                if (Firearm.Busy) MechanismHandling.Cancel(ref Firearm, gun);
                _pull = true;
                return "the finger pulls";
            }
            if (Firearm.Busy) FirearmMechanics.Cancel(ref Firearm);
            Firearm.CycleLeft = 0f;
            result = FirearmMechanics.PullTrigger(ref Firearm) switch
            {
                TriggerResult.Fired => "bang",
                TriggerResult.Click => "click (nothing chambered)",
                _ => Firearm.Safety ? "blocked: safety on" : Firearm.SlideLocked ? "blocked: slide open" : "blocked: hammer down",
            };
        }
        else if (Enum.TryParse<FirearmStep>(ev, true, out var step) && step != FirearmStep.None)
        {
            if (Mechanism is { } m)
            {
                // The step takes its own time, in Advance.
                if (Firearm.Busy) MechanismHandling.Cancel(ref Firearm, m);
                result = MechanismHandling.TryStart(ref Firearm, m, step) ? "started" : $"can't: {MechanismHandling.CannotStart(Firearm, m, step)}";
            }
            else if (FirearmMechanics.CannotStart(Firearm, step) is { } why) result = $"can't: {why}";
            else
            {
                FirearmMechanics.Complete(ref Firearm, step);
                result = step == FirearmStep.PressCheck ? $"chamber: {Firearm.CheckedChamber}" : "done";
            }
        }
        else
        {
            switch (ev.ToLowerInvariant())
            {
                case "nock": result = ArrowNocked ? "already nocked" : "arrow nocked"; ArrowNocked = true; break;
                case "loose": result = ArrowNocked ? "arrow away" : "dry loose"; if (ArrowNocked) ArrowsLoosed++; ArrowNocked = false; break;
                case "release": Throws++; result = $"thrown ({Throws})"; break;
                case "strike": Strikes++; result = $"hit window ({Strikes})"; break;
                default: result = "tag"; break;
            }
        }
        Note($"{ev}: {result}");
        return result;
    }

    public string Describe()
    {
        var kind = _def?.Function.Kind ?? WeaponKind.Firearm;
        return kind switch
        {
            WeaponKind.Firearm when Mechanism is { } m && Firearm.Mechanism is { } s => Parts(m, s),
            WeaponKind.Firearm => FirearmMechanics.Describe(Firearm).Replace(" | ", "\n"),
            WeaponKind.Bow => $"arrow {(ArrowNocked ? "nocked" : "not nocked")}, loosed {ArrowsLoosed}\nstring back {String.Pull * 1000f:0} mm",
            WeaponKind.Throwable => $"thrown {Throws}",
            _ => $"strikes {Strikes}",
        };
    }

    private string Parts(WeaponMechanism m, MechanismState s)
    {
        string chamber = m.HasCylinder ? string.Concat(s.Chambers.Select((c, i) => (i == s.AtHammer ? ">" : " ") + (c == ChamberState.Live ? "o" : c == ChamberState.Empty ? "-" : "x"))) : Firearm.Chamber.ToString();
        var lines = new List<string> { $"chamber {chamber}, magazine {(Firearm.MagazineInserted ? Firearm.MagazineRounds.ToString() : "out")}, {MechanismSimulation.Mode(m, Firearm)}" };
        for (int i = 0; i < m.Parts.Count; i++)
        {
            bool caught = false;
            for (int l = 0; l < m.Links.Count; l++) caught |= (s.Holding & 1u << l) != 0 && m.Links[l].Part == m.Parts[i].Name;
            lines.Add($"{m.Parts[i].Name,-12}{s.X[i] * 1000f,6:0.0} /{m.Parts[i].Travel * 1000f,5:0.0} mm{(i == HeldPart ? "  in hand" : caught ? "  caught" : "")}");
        }
        return string.Join('\n', lines);
    }
}

