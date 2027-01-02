using System.Collections.Immutable;
using System.Globalization;
using Asswipe.Client.Graphics;
using Asswipe.Client.Systems.UI;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Editor;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
using Asswipe.Shared.YAML;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// The house editor of the Map Editor: how the houses of a town are built, as rows of its property table. A change shows on every house of
/// that design at once. Designs are saved with the map, each in its own file.
/// </summary>
/// <param name="changed">A design was edited, added or taken away.</param>
public sealed class MapHouses(PrototypeManager proto, Action<string> changed)
{
    private enum Page { Shape, Floors, Openings, Roof, Extras, Colours, Towns }

    private static readonly (Page Page, string Name)[] Pages =
    [
        (Page.Shape, "Shape"), (Page.Floors, "Floors and stairs"), (Page.Openings, "Doors and windows"), (Page.Roof, "Roof"),
        (Page.Extras, "Porches, signs, turrets"), (Page.Colours, "Colours"), (Page.Towns, "Where towns use it"),
    ];
    private const string TownPicks = "(town picks)";

    private readonly List<PropertyTable.Row> _rows = new();
    private Page _page;
    private int _item;
    private ImmutableSortedDictionary<string, string> _saved = ImmutableSortedDictionary<string, string>.Empty;

    /// <summary>The design that is edited, or none.</summary>
    public string Id { get; private set; } = string.Empty;
    public bool Open => Id.Length > 0;
    public IReadOnlyList<PropertyTable.Row> Rows => _rows;
    /// <summary>Every design as it is now, as text. It stays what it is when a design changes: for undo.</summary>
    public ImmutableSortedDictionary<string, string> Now { get; private set; } = ImmutableSortedDictionary<string, string>.Empty;
    public bool Unsaved => !Same(Now, _saved);

    private SettlementBuildingPrototype? Building => Open ? proto.TryIndex<SettlementBuildingPrototype>(Id) : null;

    /// <summary>The map editor opened: what is there now is what is saved.</summary>
    public void Start()
    {
        Close();
        _saved = Now = proto.EnumeratePrototypes<SettlementBuildingPrototype>().ToImmutableSortedDictionary(b => b.ID, HouseFiles.Write, StringComparer.OrdinalIgnoreCase);
    }

    public bool Edit(string id)
    {
        if (proto.TryIndex<SettlementBuildingPrototype>(id) == null) return false;
        if (Id != id) _item = 0;
        Id = id;
        Build();
        return true;
    }

    public void Close()
    {
        Id = string.Empty;
        _rows.Clear();
    }

    /// <summary>Writes the designs that changed. Returns how many.</summary>
    public int Save()
    {
        int count = 0;
        foreach (var (id, text) in Now)
        {
            if (_saved.GetValueOrDefault(id) == text) continue;
            HouseFiles.Save(proto.Index<SettlementBuildingPrototype>(id));
            count++;
        }
        _saved = Now;
        return count;
    }

    /// <summary>Takes back what wasn't saved.</summary>
    public void Revert() => Restore(_saved);

    /// <summary>Makes every design what it was.</summary>
    public void Restore(ImmutableSortedDictionary<string, string> then)
    {
        if (ReferenceEquals(then, Now)) return;
        foreach (var (id, text) in then)
            if (Now.GetValueOrDefault(id) != text) Register(HouseFiles.Read(text));
        foreach (string id in Now.Keys.Where(id => !then.ContainsKey(id)).ToList())
        {
            proto._dataPrototypes[typeof(SettlementBuildingPrototype)].Remove(id);
            changed(id);
        }
        Now = then;
        if (Open && Building == null) Close();
        Build();
    }

    /// <summary>Copies a design. Towns don't pick the copy on their own: it stands where it is put.</summary>
    public string Copy(string id)
    {
        if (proto.TryIndex<SettlementBuildingPrototype>(id) is not { } from) return string.Empty;
        var made = StateCopy.Of(from);
        int number = 2;
        string stem = id.TrimEnd("0123456789".ToCharArray()), name = from.DisplayName.TrimEnd(" 0123456789".ToCharArray());
        while (Now.ContainsKey(stem + number)) number++;
        (made.ID, made.DisplayName, made.Weight) = (stem + number, $"{name} {number}", 0f);
        Register(made);
        Now = Now.SetItem(made.ID, HouseFiles.Write(made));
        return made.ID;
    }

    private void Register(SettlementBuildingPrototype building)
    {
        proto._dataPrototypes[typeof(SettlementBuildingPrototype)][building.ID] = building;
        changed(building.ID);
    }

    /// <summary>Changes the design, and how much room its houses take with it.</summary>
    private void Set(Action<HouseDesign> edit)
    {
        if (Building is not { } b) return;
        var was = HouseDesigns.Size(b.House);
        edit(b.House);
        var size = HouseDesigns.Size(b.House) - was;
        b.Footprint = new(MathF.Round(b.Footprint.X + size.X, 2), MathF.Round(b.Footprint.Y + size.Z, 2));
        b.Height = MathF.Round(b.Height + size.Y, 2);
        Changed(b);
    }

    private void Changed(SettlementBuildingPrototype b)
    {
        Now = Now.SetItem(b.ID, HouseFiles.Write(b));
        changed(b.ID);
    }

    /// <summary>Adds one of what the page lists. Returns what to say about it.</summary>
    public string Add(bool copy)
    {
        if (Building?.House is not { } d) return "Click a house first.";
        int count = Count(d);
        bool from = copy && _item < count;
        switch (_page)
        {
            case Page.Floors:
                if (d.Floors.Count >= HouseDesigns.MostFloors) return $"A house has up to {HouseDesigns.MostFloors} floors.";
                Set(h => HouseDesigns.AddFloor(h));
                break;
            case Page.Openings:
                var opening = from ? StateCopy.Of(d.Openings[_item]) : HouseDesigns.NewOpening(HouseOpeningKind.Window);
                if (!TryPlace(d, opening)) return "There is no room left on that wall. Move or narrow another opening first.";
                Set(h => h.Openings.Add(opening));
                break;
            case Page.Roof:
                var dormer = new HouseDormer { Width = from ? d.Roof.Dormers[_item].Width : 1.6f };
                bool room = false;
                foreach (float along in Spots(d.Floors[^1].Width))
                {
                    dormer.Along = along;
                    var test = StateCopy.Of(d);
                    test.Roof.Dormers.Add(StateCopy.Of(dormer));
                    if (HouseDesigns.Fitted(test).Roof.Dormers.Count <= HouseDesigns.Fitted(d).Roof.Dormers.Count) continue;
                    room = true;
                    break;
                }
                if (!room) return "There is no room left for another attic window.";
                Set(h => h.Roof.Dormers.Add(dormer));
                break;
            case Page.Extras:
                var part = from ? StateCopy.Of(d.Parts[_item]) : HouseDesigns.NewPart(HousePartKind.Porch, d);
                if (from) part.Along += 0.8f;
                Set(h => h.Parts.Add(part));
                break;
            default: return "Pick floors, doors and windows, roof, or porches first: those can be added to.";
        }
        _item = Count(d) - 1;
        Build();
        return "Added.";
    }

    public string Remove()
    {
        if (Building?.House is not { } d) return "Click a house first.";
        if (_item >= Count(d)) return "There is nothing here to remove.";
        if (_page == Page.Floors && d.Floors.Count <= 1) return "A house needs a floor.";
        Set(h =>
        {
            switch (_page)
            {
                case Page.Floors: HouseDesigns.RemoveFloor(h, _item); break;
                case Page.Openings: h.Openings.RemoveAt(_item); break;
                case Page.Roof: h.Roof.Dormers.RemoveAt(_item); break;
                case Page.Extras: h.Parts.RemoveAt(_item); break;
            }
        });
        _item = Math.Max(0, _item - 1);
        Build();
        return "Removed.";
    }

    private int Count(HouseDesign d) => _page switch { Page.Floors => d.Floors.Count, Page.Openings => d.Openings.Count, Page.Roof => d.Roof.Dormers.Count, Page.Extras => d.Parts.Count, _ => 0 };

    /// <summary>Places along a wall, from its middle outward.</summary>
    private static IEnumerable<float> Spots(float length)
    {
        yield return 0f;
        for (float at = 0.2f; at < length * 0.5f; at += 0.2f) { yield return at; yield return -at; }
    }

    private static bool TryPlace(HouseDesign d, HouseOpening o)
    {
        int fits = HouseDesigns.Fitted(d).Openings.Count;
        foreach (float along in Spots(HouseDesigns.WallLength(d.Floors[Math.Clamp(o.Floor, 0, d.Floors.Count - 1)], o.Side)))
        {
            o.Along = along;
            var test = StateCopy.Of(d);
            test.Openings.Add(StateCopy.Of(o));
            if (HouseDesigns.Fitted(test).Openings.Count > fits) return true;
        }
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Rows
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>Lists the rows of the page that is open.</summary>
    public void Build()
    {
        _rows.Clear();
        if (Building is not { } b) return;
        var d = b.House;
        _item = Math.Clamp(_item, 0, Math.Max(0, Count(d) - 1));
        _rows.Add(new("House", () => Building?.DisplayName ?? "", SetText: t => { b.DisplayName = t; Changed(b); return true; }));
        _rows.Add(PropertyTable.Row.Of("Edit", () => Pages.First(p => p.Page == _page).Name, () => Pages.Select(p => p.Name).ToList(),
            name => (_page, _item) = (Pages.First(p => p.Name == name).Page, 0)));
        switch (_page)
        {
            case Page.Shape: ShapeRows(d); break;
            case Page.Floors: FloorRows(d); break;
            case Page.Openings: OpeningRows(d); break;
            case Page.Roof: RoofRows(d); break;
            case Page.Extras: PartRows(d); break;
            case Page.Colours: ColourRows(b); break;
            case Page.Towns: TownRows(b); break;
        }
    }

    private static string F(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>A number of meters, or of <paramref name="unit"/>.</summary>
    private void Num(string name, Func<HouseDesign, float> get, Action<HouseDesign, float> set, string unit = "m") =>
        _rows.Add(new(name, () => Building is { } b ? $"{F(get(b.House))} {unit}".TrimEnd() : "", v => Set(d => set(d, v))));

    private void Pick<T>(string name, Func<HouseDesign, T> get, Action<HouseDesign, T> set, params (T Value, string Name)[] of) where T : struct, Enum =>
        _rows.Add(PropertyTable.Row.Of(name, () => Building is { } b ? of.First(o => o.Value.Equals(get(b.House))).Name : "", () => of.Select(o => o.Name).ToList(),
            picked => Set(d => set(d, of.First(o => o.Name == picked).Value))));

    private void Item(string name, HouseDesign d, Func<int, string> describe)
    {
        List<string> All() => Enumerable.Range(0, Count(d)).Select(i => $"{i + 1}: {describe(i)}").ToList();
        _rows.Add(PropertyTable.Row.Of(name, () => _item < Count(d) ? All()[_item] : "(none: press Add)", All, picked => _item = All().IndexOf(picked)));
    }

    private void ShapeRows(HouseDesign d)
    {
        _rows.Add(PropertyTable.Row.Of("Crookedness", () => HouseDesigns.PresetOf(d.Shape), () => HouseDesigns.Presets.Select(p => p.Name).ToList(),
            name => Set(h => h.Shape = HouseDesigns.WithSeed(HouseDesigns.Presets.First(p => p.Name == name).Shape, h.Shape.Seed))));
        Num("Width", h => h.Floors[0].Width, (h, v) => HouseDesigns.Resize(h, Math.Clamp(v, 5f, 18f), h.Floors[0].Depth));
        Num("Depth", h => h.Floors[0].Depth, (h, v) => HouseDesigns.Resize(h, h.Floors[0].Width, Math.Clamp(v, 5f, 16f)));
        Num("Wider at the base", h => h.Shape.Flare, (h, v) => h.Shape.Flare = Math.Clamp(v, 0f, 0.9f));
        Num("Lean right", h => h.Shape.LeanRight, (h, v) => h.Shape.LeanRight = Math.Clamp(v, -8f, 8f), "deg");
        Num("Lean to street", h => h.Shape.LeanForward, (h, v) => h.Shape.LeanForward = Math.Clamp(v, -8f, 8f), "deg");
        Num("Bulging walls", h => h.Shape.Bulge, (h, v) => h.Shape.Bulge = Math.Clamp(v, 0f, 0.5f));
        Num("Twist", h => h.Shape.Twist, (h, v) => h.Shape.Twist = Math.Clamp(v, -10f, 10f), "deg");
        Num("Uneven corners", h => h.Shape.Wobble, (h, v) => h.Shape.Wobble = Math.Clamp(v, 0f, 0.35f));
        Num("Sagging ridge", h => h.Shape.Sag, (h, v) => h.Shape.Sag = Math.Clamp(v, 0f, 1.2f));
        Num("Curled eaves", h => h.Shape.Curl, (h, v) => h.Shape.Curl = Math.Clamp(v, 0f, 0.8f));
        Num("Versions in town", h => h.Shape.Versions, (h, v) => h.Shape.Versions = Math.Clamp((int)MathF.Round(v), 1, HouseDesigns.MostVersions), "");
        Num("Seed", h => h.Shape.Seed, (h, v) => h.Shape.Seed = (int)MathF.Round(Math.Clamp(v, 0f, 9999f)), "");
    }

    private void FloorRows(HouseDesign d)
    {
        Item("Floor", d, i => i == 0 ? "ground" : i == d.Floors.Count - 1 ? "top" : "upper");
        int at = _item;
        Num("Height", h => h.Floors[at].Height, (h, v) => h.Floors[at].Height = Math.Clamp(v, 2.6f, 5.5f));
        if (at > 0)
        {
            Num("Overhang sides", h => (h.Floors[at].Width - h.Floors[at - 1].Width) * 0.5f, (h, v) => Widen(h, at, Math.Clamp(v, 0f, 1.2f) * 2f + h.Floors[at - 1].Width - h.Floors[at].Width, 0f));
            Num("Overhang street", h => (h.Floors[at].Depth - h.Floors[at - 1].Depth) * 0.5f, (h, v) => Widen(h, at, 0f, Math.Clamp(v, 0f, 1.2f) * 2f + h.Floors[at - 1].Depth - h.Floors[at].Depth));
        }
        Pick("Timber", h => h.Floors[at].Timber, (h, v) => h.Floors[at].Timber = v, (HouseTimber.Framed, "all around"), (HouseTimber.Corners, "corners only"), (HouseTimber.None, "none"));
        Num("Brackets in front", h => h.Floors[at].Brackets, (h, v) => h.Floors[at].Brackets = (int)MathF.Round(Math.Clamp(v, 0f, 12f)), "");
        Num("Brackets on sides", h => h.Floors[at].SideBrackets, (h, v) => h.Floors[at].SideBrackets = (int)MathF.Round(Math.Clamp(v, 0f, 12f)), "");
        if (d.Floors[at].Stairs == null) return;
        Num("Stairs right", h => h.Floors[at].Stairs!.X, (h, v) => h.Floors[at].Stairs!.X = v);
        Num("Stairs to street", h => h.Floors[at].Stairs!.Z, (h, v) => h.Floors[at].Stairs!.Z = v);
        Num("Stairs width", h => h.Floors[at].Stairs!.Width, (h, v) => h.Floors[at].Stairs!.Width = Math.Clamp(v, 1f, 1.8f));
        Num("Stairs length", h => h.Floors[at].Stairs!.Run, (h, v) => h.Floors[at].Stairs!.Run = Math.Clamp(v, 3f, 8f));
    }

    /// <summary>A floor carries the ones over it along.</summary>
    private static void Widen(HouseDesign d, int from, float wider, float deeper)
    {
        for (int i = from; i < d.Floors.Count; i++) { d.Floors[i].Width += wider; d.Floors[i].Depth += deeper; }
    }

    private static readonly (HouseSide, string)[] Sides = [(HouseSide.Front, "street"), (HouseSide.Back, "back"), (HouseSide.Right, "right"), (HouseSide.Left, "left")];
    private static readonly (HouseTop, string)[] Tops = [(HouseTop.Square, "square"), (HouseTop.Keystone, "square, keystone"), (HouseTop.Round, "round arch")];

    private void FloorRow(Func<HouseDesign, int> get, Action<HouseDesign, int> set) =>
        Num("On floor", h => get(h) + 1, (h, v) => set(h, Math.Clamp((int)MathF.Round(v), 1, h.Floors.Count) - 1), "");

    private void OpeningRows(HouseDesign d)
    {
        Item("Opening", d, i =>
        {
            var o = d.Openings[i];
            return $"{(o.Kind == HouseOpeningKind.Door ? "door" : "window")}, {Sides.First(s => s.Item1 == o.Side).Item2}, floor {o.Floor + 1}";
        });
        if (_item >= d.Openings.Count) return;
        int at = _item;
        HouseOpening Of(HouseDesign h) => h.Openings[at];
        _rows.Add(new("Fits", () => at < d.Openings.Count && Fits(d, at) ? "yes" : "no room: left out"));
        Pick("Kind", h => Of(h).Kind, (h, v) =>
        {
            var made = HouseDesigns.NewOpening(v);
            (Of(h).Kind, Of(h).Sill, Of(h).Width, Of(h).Height) = (v, made.Sill, made.Width, made.Height);
        }, (HouseOpeningKind.Window, "window"), (HouseOpeningKind.Door, "door"));
        Pick("Wall", h => Of(h).Side, (h, v) => Of(h).Side = v, Sides);
        FloorRow(h => Of(h).Floor, (h, v) => Of(h).Floor = v);
        Num("Along the wall", h => Of(h).Along, (h, v) => Of(h).Along = Math.Clamp(v, -9f, 9f));
        if (d.Openings[at].Kind == HouseOpeningKind.Window) Num("Over the floor", h => Of(h).Sill, (h, v) => Of(h).Sill = Math.Clamp(v, 0.3f, 4.5f));
        Num("Width", h => Of(h).Width, (h, v) => Of(h).Width = Math.Clamp(v, 0.45f, 6f));
        Num("Height", h => Of(h).Height, (h, v) => Of(h).Height = Math.Clamp(v, 0.45f, 5f));
        Pick("Top", h => Of(h).Top, (h, v) => Of(h).Top = v, Tops);
        if (d.Openings[at].Kind == HouseOpeningKind.Window)
            _rows.Add(PropertyTable.Row.Flag("Shutters", () => at < d.Openings.Count && d.Openings[at].Shutters, v => Set(h => Of(h).Shutters = v)));
        _rows.Add(PropertyTable.Row.Of("All tops", () => "(set them all)", () => Tops.Select(t => t.Item2).ToList(), name => Set(h =>
        {
            var top = Tops.First(t => t.Item2 == name).Item1;
            foreach (var o in h.Openings) o.Top = top;
            foreach (var turret in h.Parts) turret.Top = top;
        })));
    }

    /// <summary>Whether an opening is built: it is missing without it when it has room.</summary>
    private static bool Fits(HouseDesign d, int index)
    {
        var without = StateCopy.Of(d);
        without.Openings.RemoveAt(index);
        var (with, left) = (HouseDesigns.Fitted(d).Openings, HouseDesigns.Fitted(without).Openings);
        // The only front door comes back by itself.
        return with.Count > left.Count || d.Openings[index] is { Kind: HouseOpeningKind.Door, Side: HouseSide.Front };
    }

    private void RoofRows(HouseDesign d)
    {
        Pick("Roof", h => h.Roof.Kind, (h, v) => h.Roof.Kind = v, (HouseRoofKind.Gable, "gable"), (HouseRoofKind.Hip, "hip"));
        Num("Height", h => h.Roof.Height, (h, v) => h.Roof.Height = Math.Clamp(v, 0.9f, 9f));
        Num("Overhang", h => h.Roof.Overhang, (h, v) => h.Roof.Overhang = Math.Clamp(v, 0.1f, 1.2f));
        Item("Attic window", d, i => $"at {F(d.Roof.Dormers[i].Along)} m");
        if (_item >= d.Roof.Dormers.Count) return;
        int at = _item;
        Num("Along the roof", h => h.Roof.Dormers[at].Along, (h, v) => h.Roof.Dormers[at].Along = Math.Clamp(v, -9f, 9f));
        Num("Width", h => h.Roof.Dormers[at].Width, (h, v) => h.Roof.Dormers[at].Width = Math.Clamp(v, 0.9f, 2.6f));
    }

    private void PartRows(HouseDesign d)
    {
        Item("Extra", d, i => d.Parts[i].Kind.ToString().ToLowerInvariant());
        if (_item >= d.Parts.Count) return;
        int at = _item;
        HousePart Of(HouseDesign h) => h.Parts[at];
        Pick("Kind", h => Of(h).Kind, (h, v) => h.Parts[at] = HouseDesigns.NewPart(v, h), (HousePartKind.Porch, "porch roof"), (HousePartKind.Bay, "bay window"), (HousePartKind.Sign, "hanging sign"),
            (HousePartKind.Turret, "corner turret"), (HousePartKind.Chimney, "chimney"));
        var kind = d.Parts[at].Kind;
        if (kind == HousePartKind.Turret && d.Floors.Count == 1) _rows.Add(new("Fits", () => "needs an upper floor"));
        if (kind != HousePartKind.Chimney) FloorRow(h => Of(h).Floor, (h, v) => Of(h).Floor = v);
        if (kind == HousePartKind.Sign) Pick("Wall", h => Of(h).Side, (h, v) => Of(h).Side = v, Sides);
        if (kind != HousePartKind.Turret) Num(kind == HousePartKind.Chimney ? "To the right" : "Along the wall", h => Of(h).Along, (h, v) => Of(h).Along = Math.Clamp(v, -9f, 9f));
        if (kind == HousePartKind.Chimney) Num("To the street", h => Of(h).Forward, (h, v) => Of(h).Forward = Math.Clamp(v, -8f, 8f));
        Num(kind == HousePartKind.Chimney ? "Over the walls" : "Over the floor", h => Of(h).Up, (h, v) => Of(h).Up = Math.Clamp(v, -0.6f, 9f));
        if (kind is HousePartKind.Porch or HousePartKind.Bay or HousePartKind.Turret) Num("Width", h => Of(h).Width, (h, v) => Of(h).Width = Math.Clamp(v, 1f, 12f));
        if (kind is HousePartKind.Bay or HousePartKind.Turret or HousePartKind.Chimney) Num("Height", h => Of(h).Height, (h, v) => Of(h).Height = Math.Clamp(v, 1f, 8f));
        if (kind is HousePartKind.Porch or HousePartKind.Bay) Num("Sticks out", h => Of(h).Out, (h, v) => Of(h).Out = Math.Clamp(v, 0.3f, 1.6f));
        if (kind != HousePartKind.Turret) return;
        Num("Roof radius", h => Of(h).Out, (h, v) => Of(h).Out = Math.Clamp(v, 1f, 4f));
        Num("Roof height", h => Of(h).Peak, (h, v) => Of(h).Peak = Math.Clamp(v, 1f, 8f));
        Pick("Window tops", h => Of(h).Top, (h, v) => Of(h).Top = v, Tops);
    }

    private void ColourRows(SettlementBuildingPrototype b)
    {
        void Colour(string name, HousePalette.Entry[] from, Func<HouseDesign, string> get, Action<HouseDesign, string> set) =>
            _rows.Add(PropertyTable.Row.Of(name, () => get(b.House).Length == 0 ? TownPicks : get(b.House), () => from.Select(e => e.Name).Prepend(TownPicks).ToList(),
                v => Set(h => set(h, v == TownPicks ? string.Empty : v))));
        Colour("Walls", HousePalette.Walls, h => h.Walls, (h, v) => h.Walls = v);
        Colour("Roof tiles", HousePalette.Tiles, h => h.Tiles, (h, v) => h.Tiles = v);
        _rows.Add(PropertyTable.Row.Flag("Surface", () => b.TrimStyle == "ArchTown", v => { b.TrimStyle = v ? "ArchTown" : "ArchVillage"; Changed(b); }, "town", "village"));
    }

    private void TownRows(SettlementBuildingPrototype b)
    {
        void Town(string name, Func<float> get, Action<float> set, string unit = "") => _rows.Add(new(name, () => $"{F(get())} {unit}".TrimEnd(), v => { set(v); Changed(b); }));
        Town("How often", () => b.Weight, v => b.Weight = Math.Clamp(v, 0f, 20f));
        foreach (var style in Enum.GetValues<SettlementStyle>())
            _rows.Add(PropertyTable.Row.Flag($"In a {style.ToString().ToLowerInvariant()}", () => b.Styles.Contains(style), v =>
            {
                // With none left it would be in all of them.
                if (!v && b.Styles.Count == 1) return;
                b.Styles.Remove(style);
                if (v) b.Styles.Add(style);
                Changed(b);
            }));
        _rows.Add(PropertyTable.Row.Flag("Rather on corners", () => b.CornerPreferred, v => { b.CornerPreferred = v; Changed(b); }));
        Town("Least density", () => b.MinDensity, v => b.MinDensity = Math.Clamp(v, 0f, 1f));
        Town("Most density", () => b.MaxDensity, v => b.MaxDensity = Math.Clamp(v, 0f, 1f));
        Town("Steepest ground", () => b.MaxSlopeDeg, v => b.MaxSlopeDeg = Math.Clamp(v, 2f, 45f), "deg");
        Town("Plot width", () => b.Footprint.X, v => b.Footprint = b.Footprint with { X = Math.Clamp(v, 4f, 24f) }, "m");
        Town("Plot depth", () => b.Footprint.Y, v => b.Footprint = b.Footprint with { Y = Math.Clamp(v, 4f, 24f) }, "m");
    }

    private static bool Same(ImmutableSortedDictionary<string, string> a, ImmutableSortedDictionary<string, string> b) =>
        ReferenceEquals(a, b) || a.Count == b.Count && a.All(p => b.GetValueOrDefault(p.Key) == p.Value);
}
