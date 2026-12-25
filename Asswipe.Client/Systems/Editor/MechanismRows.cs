using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;
using Row = Asswipe.Client.Systems.UI.PropertyTable.Row;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The Weapon Editor's rows for a weapon's working parts, the links between them, and a bow's limbs.</summary>
public static class MechanismRows
{
    public const string PartRow = "Working part", LinkRow = "Link", LimbRow = "Limb";
    private const string None = "(none)";

    /// <summary>Rows that only pick what is shown; choosing one changes nothing about the weapon.</summary>
    public static bool Picks(string row) => row is PartRow or LinkRow or LimbRow;

    public static void Parts(List<Row> rows, WeaponDefinitionPrototype def, WeaponBench bench)
    {
        if (def.Function.Kind == WeaponKind.Bow)
        {
            Bow(rows, def, bench);
            return;
        }
        rows.Add(Row.Flag("Has working parts", () => def.Mechanism != null, yes => def.Mechanism = yes ? def.Mechanism ?? new WeaponMechanism() : null));
        if (def.Mechanism is not { } m) return;
        rows.Add(Row.Flag("Add part", () => false, add =>
        {
            if (!add) return;
            m.Parts.Add(new MechanismPart { Name = Unique("Part", m) });
            bench.Part = m.Parts.Count - 1;
        }));
        if (m.Parts.Count > 0)
        {
            bench.Part = Math.Clamp(bench.Part, 0, m.Parts.Count - 1);
            var p = m.Parts[bench.Part];
            rows.Add(new Row(PartRow, () => $"{m.Parts.IndexOf(p) + 1}/{m.Parts.Count} {p.Name}", Choices: () => m.Parts.Select(x => x.Name).ToList(), Choose: i => bench.Part = i));
            rows.Add(new Row("Name", () => p.Name, SetText: name => Rename(m, p, name.Trim())));
            rows.Add(Pick("Bone", () => p.Bone, () => bench.Bones, v => p.Bone = v));
            rows.Add(Row.Of("Motion", () => p.Motion, v => p.Motion = v));
            Vector(rows, "Axis", () => p.Axis, v => p.Axis = v, x => $"{x:0.###}");
            rows.Add(new Row("Travel", () => Mm(p.Travel), v => p.Travel = MathF.Max(0.0001f, v)));
            if (p.Motion == MechanismMotion.Turn) rows.Add(new Row("Arm", () => Mm(p.Arm), v => p.Arm = MathF.Max(0.0005f, v)));
            rows.Add(new Row("Mass", () => $"{p.Mass:0.###} kg", v => p.Mass = MathF.Max(0.001f, v)));
            rows.Add(new Row("Spring", () => $"{p.Spring:0.#} N/m", v => p.Spring = MathF.Max(0f, v)));
            rows.Add(new Row("Preload", () => $"{p.Preload:0.##} N", v => p.Preload = MathF.Max(0f, v)));
            rows.Add(new Row("Friction", () => $"{p.Damping:0.##} N s/m", v => p.Damping = MathF.Max(0f, v)));
            rows.Add(new Row("Bounce", () => $"{p.Bounce:0.##}", v => p.Bounce = Math.Clamp(v, 0f, 0.95f)));
            rows.Add(Row.Flag("Safety locks it", () => p.SafetyLocks, v => p.SafetyLocks = v));
            rows.Add(Row.Flag("Remove part", () => false, remove =>
            {
                if (!remove) return;
                Rename(m, p, string.Empty);
                m.Parts.Remove(p);
            }));
        }

        IReadOnlyList<string> Names() => m.Parts.Select(x => x.Name).ToList();
        rows.Add(Pick("Finger pulls", () => m.Trigger, Names, v => m.Trigger = v));
        rows.Add(Pick("Hand racks", () => m.Handle, Names, v => m.Handle = v));
        rows.Add(Pick("Closes the breech", () => m.Bolt, Names, v => m.Bolt = v));
        rows.Add(Pick("Thumb cocks", () => m.Hammer, Names, v => m.Hammer = v));
        rows.Add(Pick("Magazine or crane", () => m.Magazine, Names, v => m.Magazine = v));
        rows.Add(Pick("Cylinder", () => m.Cylinder, Names, v => m.Cylinder = v));
        rows.Add(Pick("Ejector star", () => m.Ejector, Names, v => m.Ejector = v));
        rows.Add(Pick("Selector", () => m.SelectorPart, Names, v => m.SelectorPart = v));
        rows.Add(new Row("Chambered round", () => m.Round.Length == 0 ? None : m.Round, SetText: v => { m.Round = v.Trim(); return true; }));
        rows.Add(Pick("Magazine's round", () => m.MagazineRound, () => bench.Bones, v => m.MagazineRound = v));
        rows.Add(new Row("Press check", () => Mm(m.PressCheckTravel), v => m.PressCheckTravel = MathF.Max(0f, v)));
        rows.Add(new Row("Handling lean", () => $"{m.HandlingCant:0} deg", v => m.HandlingCant = Math.Clamp(v, -90f, 90f)));
        rows.Add(new Row("Finger speed", () => $"{m.FingerSpeed:0.###} m/s", v => m.FingerSpeed = MathF.Max(0.01f, v)));
        rows.Add(new Row("Weight in the hand", () => $"{m.Hold.Mass:0.##} kg", v => m.Hold.Mass = MathF.Max(0.1f, v)));
        rows.Add(new Row("Hold stiffness", () => $"{m.Hold.Stiffness:0} N/m", v => m.Hold.Stiffness = MathF.Max(100f, v)));
        rows.Add(new Row("Hold against tipping", () => $"{m.Hold.TurnStiffness:0.#} N m/rad", v => m.Hold.TurnStiffness = MathF.Max(1f, v)));
        rows.Add(new Row("Hardest pull", () => $"{m.Hold.MostPull:0} N", v => m.Hold.MostPull = MathF.Max(0f, v)));
    }

    public static void Links(List<Row> rows, WeaponDefinitionPrototype def, WeaponBench bench)
    {
        if (def.Mechanism is not { Parts.Count: > 0 } m)
        {
            rows.Add(new Row("(no working parts)", () => "add them on the Works tab"));
            return;
        }
        rows.Add(Row.Flag("Add link", () => false, add =>
        {
            if (!add) return;
            m.Links.Add(new MechanismLink { Part = m.Parts[Math.Clamp(bench.Part, 0, m.Parts.Count - 1)].Name });
            bench.Link = m.Links.Count - 1;
        }));
        if (m.Links.Count == 0) return;
        bench.Link = Math.Clamp(bench.Link, 0, m.Links.Count - 1);
        var l = m.Links[bench.Link];
        IReadOnlyList<string> Names() => m.Parts.Select(x => x.Name).ToList();
        rows.Add(new Row(LinkRow, () => $"{m.Links.IndexOf(l) + 1}/{m.Links.Count} {Title(l)}", Choices: () => m.Links.Select((x, i) => $"{i + 1} {Title(x)}").ToList(), Choose: i => bench.Link = i));
        rows.Add(Row.Of("Kind", () => l.Kind, v => l.Kind = v));
        rows.Add(new Row("Means", () => Meaning(l)));
        rows.Add(Pick("Part", () => l.Part, Names, v => l.Part = v));
        if (l.Kind is MechanismLinkKind.Catch or MechanismLinkKind.Push or MechanismLinkKind.Index) rows.Add(Pick("Other part", () => l.By, Names, v => l.By = v));
        if (l.Kind is not (MechanismLinkKind.Strike or MechanismLinkKind.Drive)) rows.Add(new Row("At", () => Mm(l.At), v => l.At = v));
        if (l.Kind is MechanismLinkKind.Catch or MechanismLinkKind.Push or MechanismLinkKind.Index) rows.Add(new Row("Release", () => Mm(l.Release), v => l.Release = v));
        switch (l.Kind)
        {
            case MechanismLinkKind.Catch:
                rows.Add(Row.Flag("Lets go when under", () => l.Below, v => l.Below = v));
                rows.Add(Pick("Disconnected by", () => l.Cut, Names, v => l.Cut = v));
                if (l.Cut.Length > 0) rows.Add(new Row("Disconnects at", () => Mm(l.CutAt), v => l.CutAt = v));
                rows.Add(Row.Of("Fire modes", () => l.Modes == AllowedFireModes.None ? "all" : l.Modes.ToString(), () => new[] { "all", "Semi", "Burst", "Auto", "Semi, Burst", "Burst, Auto" },
                    v => l.Modes = v == "all" ? AllowedFireModes.None : Enum.Parse<AllowedFireModes>(v)));
                break;
            case MechanismLinkKind.Push: rows.Add(new Row("Ratio", () => $"{l.Ratio:0.###}", v => l.Ratio = v)); break;
            case MechanismLinkKind.Strike: rows.Add(new Row("Slowest hit", () => $"{l.Speed:0.##} m/s", v => l.Speed = MathF.Max(0f, v))); break;
            case MechanismLinkKind.Drive:
                rows.Add(new Row("Impulse", () => $"{l.Impulse:0.###} N s", v => l.Impulse = MathF.Max(0f, v)));
                rows.Add(new Row("Delay", () => $"{l.Delay * 1000f:0.###} ms", v => l.Delay = MathF.Max(0f, v / 1000f)));
                rows.Add(new Row("Lasts", () => $"{l.Seconds * 1000f:0.###} ms", v => l.Seconds = MathF.Max(0.0001f, v / 1000f)));
                break;
        }
        rows.Add(Pick("Needs home", () => l.Needs, Names, v => l.Needs = v));
        rows.Add(Row.Flag("Remove link", () => false, remove => { if (remove) m.Links.Remove(l); }));
    }

    private static void Bow(List<Row> rows, WeaponDefinitionPrototype def, WeaponBench bench)
    {
        rows.Add(Row.Flag("Has a string", () => def.Bow != null, yes => def.Bow = yes ? def.Bow ?? new WeaponBow() : null));
        if (def.Bow is not { } b) return;
        rows.Add(Pick("Nock bone", () => b.Nock, () => bench.Bones, v => b.Nock = v));
        rows.Add(Pick("Arrow bone", () => b.Arrow, () => bench.Bones, v => b.Arrow = v));
        rows.Add(new Row("Snap", () => $"{b.SnapFrequency:0.#} Hz", v => b.SnapFrequency = Math.Clamp(v, 0.5f, 60f)));
        rows.Add(new Row("Snap damping", () => $"{b.SnapDamping:0.##}", v => b.SnapDamping = Math.Clamp(v, 0.02f, 2f)));
        rows.Add(Row.Flag("Add limb", () => false, add =>
        {
            if (!add) return;
            b.Limbs.Add(new BowLimb());
            bench.Limb = b.Limbs.Count - 1;
        }));
        if (b.Limbs.Count == 0) return;
        bench.Limb = Math.Clamp(bench.Limb, 0, b.Limbs.Count - 1);
        var limb = b.Limbs[bench.Limb];
        rows.Add(new Row(LimbRow, () => $"{b.Limbs.IndexOf(limb) + 1}/{b.Limbs.Count} {limb.Root}", Choices: () => b.Limbs.Select((x, i) => $"{i + 1} {x.Root}").ToList(), Choose: i => bench.Limb = i));
        rows.Add(Pick("Root bone", () => limb.Root, () => bench.Bones, v => limb.Root = v));
        rows.Add(Pick("Outer bone", () => limb.Outer, () => bench.Bones, v => limb.Outer = v));
        Vector(rows, "String at", () => limb.Tip, v => limb.Tip = v, Mm);
        rows.Add(Row.Flag("Remove limb", () => false, remove => { if (remove) b.Limbs.Remove(limb); }));
    }

    /// <summary>A name out of a list, or none.</summary>
    public static Row Pick(string name, Func<string> get, Func<IReadOnlyList<string>> from, Action<string> set) =>
        Row.Of(name, () => get().Length == 0 ? None : get(), () => from().Prepend(None).ToList(), v => set(v == None ? string.Empty : v));

    /// <summary>Links and hands that named the part go with its new name; with an empty one they let go of it.</summary>
    public static bool Rename(WeaponMechanism m, MechanismPart part, string name)
    {
        if (name.Length > 0 && m.Parts.Any(p => p != part && p.Name == name)) return false;
        string old = part.Name;
        string New(string of) => of == old ? name : of;
        foreach (var l in m.Links) (l.Part, l.By, l.Cut, l.Needs) = (New(l.Part), New(l.By), New(l.Cut), New(l.Needs));
        (m.Trigger, m.Handle, m.Bolt, m.Hammer) = (New(m.Trigger), New(m.Handle), New(m.Bolt), New(m.Hammer));
        (m.Magazine, m.Cylinder, m.Ejector, m.SelectorPart) = (New(m.Magazine), New(m.Cylinder), New(m.Ejector), New(m.SelectorPart));
        part.Name = name;
        return true;
    }

    private static string Title(MechanismLink l) => l.By.Length > 0 ? $"{l.Kind} {l.Part} by {l.By}" : $"{l.Kind} {l.Part}";

    private static string Meaning(MechanismLink l) => l.Kind switch
    {
        MechanismLinkKind.Catch => $"held until {(l.By.Length > 0 ? l.By : "?")} {(l.Below ? "is back" : "has gone")}",
        MechanismLinkKind.Push => $"moves {(l.By.Length > 0 ? l.By : "?")} along",
        MechanismLinkKind.Strike => "sets off the round at home",
        MechanismLinkKind.Drive => "a shot throws it back",
        MechanismLinkKind.Eject => "going back, throws the case out",
        MechanismLinkKind.Feed => "coming home, chambers a round",
        MechanismLinkKind.HoldOpen => "stays back on an empty magazine",
        _ => "turned on one chamber"
    };

    private static string Unique(string stem, WeaponMechanism m)
    {
        for (int i = 1; ; i++) if (m.IndexOf(stem + i) < 0) return stem + i;
    }

    private static string Mm(float m) => $"{m * 1000f:0.##} mm";

    private static void Vector(List<Row> rows, string name, Func<Vector3> get, Action<Vector3> set, Func<float, string> show)
    {
        foreach (var (axis, i) in new[] { ("X", 0), ("Y", 1), ("Z", 2) })
            rows.Add(new Row($"{name} {axis}", () => show(get()[i]), v => { var all = get(); all[i] = v; set(all); }));
    }
}
