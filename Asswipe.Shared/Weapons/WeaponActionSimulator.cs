using System.Numerics;
using System.Text;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using static Asswipe.Shared.YAML.PrototypeFileWriter;

namespace Asswipe.Shared.Weapons;

/// <summary>
/// The weapon's state while an action plays in the editor: a firearm's <see cref="FirearmComponent"/> run through the
/// real <see cref="FirearmMechanics"/>, a bow's nocked arrow, a thrown weapon's count, and a log of what each event did.
/// </summary>
public sealed class WeaponActionSimulator
{
    public FirearmComponent Firearm;
    public bool ArrowNocked;
    public int ArrowsLoosed, Throws, Strikes;
    public readonly List<string> Log = new();
    public string LastEvent = string.Empty;
    private WeaponDefinitionPrototype? _def;

    public void Reset(WeaponDefinitionPrototype def)
    {
        _def = def;
        Firearm = new FirearmComponent();
        WeaponActions.ApplyTo(ref Firearm, def);
        FirearmMechanics.Initialize(ref Firearm);
        Firearm.Drawn = true;
        ArrowNocked = false;
        ArrowsLoosed = Throws = Strikes = 0;
        Log.Clear();
        LastEvent = string.Empty;
    }

    /// <summary>Runs one event (a FirearmStep name, TriggerPull, Nock, Loose, Release, Strike, or a custom tag) and logs what happened.</summary>
    public string Apply(string ev)
    {
        if (string.IsNullOrWhiteSpace(ev)) return string.Empty;
        string result;
        if (string.Equals(ev, "TriggerPull", StringComparison.OrdinalIgnoreCase) || string.Equals(ev, "Fire", StringComparison.OrdinalIgnoreCase))
        {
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
            if (FirearmMechanics.CannotStart(Firearm, step) is { } why) result = $"can't: {why}";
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
        LastEvent = $"{ev}: {result}";
        Log.Add(LastEvent);
        if (Log.Count > 8) Log.RemoveAt(0);
        return result;
    }

    public string Describe()
    {
        var kind = _def?.Function.Kind ?? WeaponKind.Firearm;
        return kind switch
        {
            WeaponKind.Firearm => FirearmMechanics.Describe(Firearm).Replace(" | ", "\n"),
            WeaponKind.Bow => $"arrow {(ArrowNocked ? "nocked" : "not nocked")}\nloosed {ArrowsLoosed}",
            WeaponKind.Throwable => $"thrown {Throws}",
            _ => $"strikes {Strikes}",
        };
    }
}

