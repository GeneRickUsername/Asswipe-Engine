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
    private enum Page { Shape, Floors, Openings, Roof, Extras, Wings, Colours, Towns }

    private static readonly (Page Page, string Name)[] Pages =
    [
        (Page.Shape, "Shape"), (Page.Floors, "Floors and stairs"), (Page.Openings, "Doors and windows"), (Page.Roof, "Roof"),
        (Page.Extras, "Porches, steps, bricks, clocks"), (Page.Wings, "Wings and towers"), (Page.Colours, "Colours"), (Page.Towns, "Where towns use it"),
    ];
    private const string TownPicks = "(town picks)", AsMain = "(as the main house)", MainHouse = "main house";

    private readonly List<PropertyTable.Row> _rows = new();
    private Page _page;
    private int _item;
    /// <summary>Which wing the pages are about, or -1 for the main house.</summary>
    private int _wing = -1;
    private ImmutableSortedDictionary<string, string> _saved = ImmutableSortedDictionary<string, string>.Empty;

    /// <summary>The design that is edited, or none.</summary>
    public string Id { get; private set; } = string.Empty;
    public bool Open => Id.Length > 0;
    /// <summary>Whether the town found room for the picked building.</summary>
    public Func<bool> Stands { get; init; } = () => true;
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
        if (Id != id) (_item, _wing) = (0, -1);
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

    /// <summary>Makes a plain house, to design a building from the ground up. It stands where it is put.</summary>
    public string New()
    {
        int number = 1;
        while (Now.ContainsKey($"Building{number}")) number++;
        var made = new SettlementBuildingPrototype { ID = $"Building{number}", DisplayName = $"Building {number}", Weight = 0f, MaxSlopeDeg = 30f, House = HouseDesigns.Blank() };
        Measure(made);
        _page = Page.Shape;
        Register(made);
        Now = Now.SetItem(made.ID, HouseFiles.Write(made));
        return made.ID;
    }

    /// <summary>Gives a building a plot as large as it is, with a strip around it.</summary>
    private static void Measure(SettlementBuildingPrototype b)
    {
        var size = HouseDesigns.Size(b.House);
        (b.Footprint, b.Height) = (new(MathF.Round(size.X + 0.2f, 2), MathF.Round(size.Z + 0.2f, 2)), MathF.Round(size.Y, 2));
    }

    private void Register(SettlementBuildingPrototype building)
    {
        proto._dataPrototypes[typeof(SettlementBuildingPrototype)][building.ID] = building;
        changed(building.ID);
    }

    /// <summary>The main house or wing of a building that is edited.</summary>
    private HouseDesign Part(HouseDesign whole) => _wing >= 0 && _wing < whole.Wings.Count ? whole.Wings[_wing].House : whole;

    /// <summary>What is built of the edited part once <paramref name="edit"/> was done to it, with everything that stands around it.</summary>
    private HouseDesign Built(Action<HouseDesign>? edit = null)
    {
        var whole = StateCopy.Of(Building!.House);
        edit?.Invoke(Part(whole));
        return Part(HouseDesigns.Fitted(whole));
    }

    /// <summary>Changes the part that is edited, and how much room the building takes with it.</summary>
    private void Set(Action<HouseDesign> edit) => SetWhole(d => edit(Part(d)));

    private void SetWhole(Action<HouseDesign> edit)
    {
        if (Building is not { } b) return;
        var was = HouseDesigns.Size(b.House);
        edit(b.House);
        var size = HouseDesigns.Size(b.House) - was;
        b.Footprint = new(MathF.Round(b.Footprint.X + size.X, 2), MathF.Round(b.Footprint.Y + size.Z, 2));
        b.Height = MathF.Round(b.Height + size.Y, 2);
        Changed(b);
    }

    private int _revision;

    private void Changed(SettlementBuildingPrototype b)
    {
        _revision++;
        Now = Now.SetItem(b.ID, HouseFiles.Write(b));
        changed(b.ID);
    }

    /// <summary>Adds one of what the page lists. Returns what to say about it.</summary>
    public string Add(bool copy)
    {
        if (Building?.House is not { } whole) return "Click a house first.";
        var d = Part(whole);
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
                if (!TryPlace(opening)) return "There is no room left on that wall. Move or narrow another opening first.";
                Set(h => h.Openings.Add(opening));
                break;
            case Page.Roof:
                var dormer = new HouseDormer { Width = from ? d.Roof.Dormers[_item].Width : 1.6f };
                bool room = false;
                int fits = Built().Roof.Dormers.Count;
                foreach (float along in Spots(d.Roof.Turned ? d.Floors[^1].Depth : d.Floors[^1].Width))
                {
                    dormer.Along = along;
                    if (Built(h => h.Roof.Dormers.Add(StateCopy.Of(dormer))).Roof.Dormers.Count <= fits) continue;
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
            case Page.Wings:
                if (whole.Wings.Count >= HouseDesigns.MostWings) return $"A building has up to {HouseDesigns.MostWings} wings.";
                HouseSide[] order = [HouseSide.Right, HouseSide.Left, HouseSide.Back, HouseSide.Front];
                HouseWing wing;
                if (from)
                {
                    wing = StateCopy.Of(whole.Wings[_item]);
                    // Move copied wing onto a free side first (or offset along the wall) so it never overlaps the source wing.
                    var freeSide = order.FirstOrDefault(s => whole.Wings.All(w => w.Side != s), wing.Side);
                    if (freeSide != wing.Side)
                    {
                        wing.Side = freeSide;
                        wing.Along = 0f;
                    }
                    else
                    {
                        float span = (wing.Side is HouseSide.Front or HouseSide.Back ? wing.House.Floors[0].Width : wing.House.Floors[0].Depth) + 0.5f;
                        wing.Along = Math.Clamp(wing.Along + (wing.Along >= 0f ? -span : span), -18f, 18f);
                    }
                }
                else
                {
                    // On a side that is still free.
                    wing = HouseDesigns.NewWing(whole, order.First(s => s == HouseSide.Front || whole.Wings.All(w => w.Side != s)));
                }
                SetWhole(h => h.Wings.Add(wing));
                break;
            default: return "Pick floors, doors and windows, roof, porches or wings first: those can be added to.";
        }
        _item = Count(d) - 1;
        Build();
        return "Added.";
    }

    public string Remove()
    {
        if (Building?.House is not { } whole) return "Click a house first.";
        var d = Part(whole);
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
                case Page.Wings: h.Wings.RemoveAt(_item); break;
            }
        });
        _item = Math.Max(0, _item - 1);
        Build();
        return "Removed.";
    }

    private int Count(HouseDesign d) => _page switch { Page.Floors => d.Floors.Count, Page.Openings => d.Openings.Count, Page.Roof => d.Roof.Dormers.Count, Page.Extras => d.Parts.Count, Page.Wings => d.Wings.Count, _ => 0 };

    /// <summary>Places along a wall, from its middle outward.</summary>
    private static IEnumerable<float> Spots(float length)
    {
        yield return 0f;
        for (float at = 0.2f; at < length * 0.5f; at += 0.2f) { yield return at; yield return -at; }
    }

    private bool TryPlace(HouseOpening o)
    {
        var d = Built();
        int fits = d.Openings.Count;
        foreach (float along in Spots(HouseDesigns.WallLength(d.Floors[Math.Clamp(o.Floor, 0, d.Floors.Count - 1)], o.Side)))
        {
            o.Along = along;
            if (Built(h => h.Openings.Add(StateCopy.Of(o))).Openings.Count > fits) return true;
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
        if (_wing >= b.House.Wings.Count) _wing = -1;
        // Wings are on the main house.
        if (_page == Page.Wings) _wing = -1;
        var d = Part(b.House);
        _item = Math.Clamp(_item, 0, Math.Max(0, Count(d) - 1));
        _rows.Add(new("House", () => Building?.DisplayName ?? "", SetText: t => { b.DisplayName = t; Changed(b); return true; }));
        _rows.Add(new("Plot", () => Building is { } b ? $"{F(b.Footprint.X)} x {F(b.Footprint.Y)} m{(Stands() ? "" : ": no room on this lot")}" : ""));
        _rows.Add(PropertyTable.Row.Of("Edit", () => Pages.First(p => p.Page == _page).Name, () => Pages.Select(p => p.Name).ToList(),
            name => (_page, _item) = (Pages.First(p => p.Name == name).Page, 0)));
        if (b.House.Wings.Count > 0 && _page is not (Page.Wings or Page.Towns))
        {
            List<string> Parts() => Building!.House.Wings.Select((w, i) => WingName(w, i)).Prepend(MainHouse).ToList();
            _rows.Add(PropertyTable.Row.Of("Of the", () => Parts()[_wing + 1], Parts, name => (_wing, _item) = (Parts().IndexOf(name) - 1, 0)));
        }
        switch (_page)
        {
            case Page.Shape: ShapeRows(d); break;
            case Page.Floors: FloorRows(d); break;
            case Page.Openings: OpeningRows(d); break;
            case Page.Roof: RoofRows(d); break;
            case Page.Extras: PartRows(d); break;
            case Page.Wings: WingRows(d); break;
            case Page.Colours: ColourRows(b); break;
            case Page.Towns: TownRows(b); break;
        }
    }

    private static string F(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>A number of meters, or of <paramref name="unit"/>.</summary>
    private void Num(string name, Func<HouseDesign, float> get, Action<HouseDesign, float> set, string unit = "m") =>
        _rows.Add(new(name, () => Building is { } b ? $"{F(get(Part(b.House)))} {unit}".TrimEnd() : "", v => Set(d => set(d, v))));

    private void Pick<T>(string name, Func<HouseDesign, T> get, Action<HouseDesign, T> set, params (T Value, string Name)[] of) where T : struct, Enum =>
        _rows.Add(PropertyTable.Row.Of(name, () => Building is { } b ? of.First(o => o.Value.Equals(get(Part(b.House)))).Name : "", () => of.Select(o => o.Name).ToList(),
            picked => Set(d => set(d, of.First(o => o.Name == picked).Value))));

    private void Item(string name, HouseDesign d, Func<int, string> describe)
    {
        List<string> All() => Enumerable.Range(0, Count(d)).Select(i => $"{i + 1}: {describe(i)}").ToList();
        _rows.Add(PropertyTable.Row.Of(name, () => _item < Count(d) ? All()[_item] : "(none: press Add)", All, picked => _item = All().IndexOf(picked)));
    }

    private static string WingName(HouseWing w, int i) => $"wing {i + 1}, {Sides.First(s => s.Item1 == w.Side).Item2}";

    private void WingRows(HouseDesign d)
    {
        Item("Wing", d, i => WingName(d.Wings[i], i));
        if (_item >= d.Wings.Count) return;
        int at = _item;
        HouseWing Of(HouseDesign h) => h.Wings[at];
        Pick("Against the", h => Of(h).Side, (h, v) => Of(h).Side = v, Sides);
        Num("Along the wall", h => Of(h).Along, (h, v) => Of(h).Along = Math.Clamp(v, -18f, 18f));
        Num("Way through", h => Of(h).Passage, (h, v) => Of(h).Passage = Math.Clamp(v, 0f, 4f));
        int cachedRev = -1;
        string cachedWays = "";
        _rows.Add(new("Ways through", () =>
        {
            if (Building is not { } b) return "";
            if (cachedRev != _revision)
            {
                cachedRev = _revision;
                cachedWays = $"{HouseDesigns.Passages(HouseDesigns.Fitted(b.House)).Count(p => p.To == at + 1)} (where floors are level)";
            }
            return cachedWays;
        }));
        Num("Width", h => Of(h).House.Floors[0].Width, (h, v) => HouseDesigns.Resize(Of(h).House, Math.Clamp(v, 4f, 18f), Of(h).House.Floors[0].Depth));
        Num("Depth", h => Of(h).House.Floors[0].Depth, (h, v) => HouseDesigns.Resize(Of(h).House, Of(h).House.Floors[0].Width, Math.Clamp(v, 4f, 16f)));
        // Everything else of it is on the other pages.
        _rows.Add(new PropertyTable.Row("Its floors and roof", () => "on the other pages"));
    }

    /// <summary>Makes the building like another one. What it is called stays.</summary>
    private void Begin(string like)
    {
        if (Building is not { } b || proto.EnumeratePrototypes<SettlementBuildingPrototype>().FirstOrDefault(o => o.DisplayName == like) is not { } from || from == b) return;
        (b.House, b.TrimStyle, b.Footprint, b.Height) = (StateCopy.Of(from.House), from.TrimStyle, from.Footprint, from.Height);
        (_wing, _item) = (-1, 0);
        Changed(b);
    }

    private void ShapeRows(HouseDesign d)
    {
        if (_wing >= 0)
        {
            Num("Width", h => h.Floors[0].Width, (h, v) => HouseDesigns.Resize(h, Math.Clamp(v, 4f, 18f), h.Floors[0].Depth));
            Num("Depth", h => h.Floors[0].Depth, (h, v) => HouseDesigns.Resize(h, h.Floors[0].Width, Math.Clamp(v, 4f, 16f)));
            _rows.Add(new PropertyTable.Row("Crookedness", () => "as the main house"));
            return;
        }
        _rows.Add(PropertyTable.Row.Of("Start over as", () => "(pick a building)", () => proto.EnumeratePrototypes<SettlementBuildingPrototype>().Where(o => o.ID != Id).Select(o => o.DisplayName).Order().ToList(), Begin));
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
            return $"{o.Kind.ToString().ToLowerInvariant()}, {Sides.First(s => s.Item1 == o.Side).Item2}, floor {o.Floor + 1}";
        });
        if (_item >= d.Openings.Count) return;
        int at = _item;
        HouseOpening Of(HouseDesign h) => h.Openings[at];
        int cachedRev = -1;
        string cachedFits = "";
        _rows.Add(new("Fits", () =>
        {
            if (Building is not { } b) return "";
            if (cachedRev != _revision)
            {
                cachedRev = _revision;
                var cur = Part(b.House);
                cachedFits = at < cur.Openings.Count && Fits(at) ? "yes" : "no room: left out";
            }
            return cachedFits;
        }));
        Pick("Kind", h => Of(h).Kind, (h, v) =>
        {
            var made = HouseDesigns.NewOpening(v);
            (Of(h).Kind, Of(h).Sill, Of(h).Width, Of(h).Height) = (v, made.Sill, made.Width, made.Height);
        }, (HouseOpeningKind.Window, "window"), (HouseOpeningKind.Door, "door"), (HouseOpeningKind.Archway, "open archway"));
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
    private bool Fits(int index)
    {
        var (with, without) = (Built().Openings, Built(h => h.Openings.RemoveAt(index)).Openings);
        // The only front door on the main house comes back by itself.
        return with.Count > without.Count || (_wing < 0 && Part(Building!.House).Openings[index] is { Kind: HouseOpeningKind.Door, Side: HouseSide.Front, Floor: 0 });
    }

    private void RoofRows(HouseDesign d)
    {
        Pick("Roof", h => h.Roof.Kind, (h, v) => h.Roof.Kind = v, (HouseRoofKind.Gable, "gable"), (HouseRoofKind.Hip, "hip"), (HouseRoofKind.Pyramid, "pointed, spire"),
            (HouseRoofKind.Mansard, "mansard"), (HouseRoofKind.Onion, "onion dome"), (HouseRoofKind.Flat, "flat, battlements"));
        Num("Height", h => h.Roof.Height, (h, v) => h.Roof.Height = Math.Clamp(v, 0.5f, 18f));
        if (d.Roof.Kind is HouseRoofKind.Flat or HouseRoofKind.Onion) return;
        _rows.Add(PropertyTable.Row.Flag("Ridge", () => Part(Building!.House).Roof.Turned, v => Set(h => h.Roof.Turned = v), "toward the street", "along the street"));
        Num("Overhang", h => h.Roof.Overhang, (h, v) => h.Roof.Overhang = Math.Clamp(v, 0.1f, 1.2f));
        if (d.Roof.Kind is not (HouseRoofKind.Gable or HouseRoofKind.Hip)) return;
        Item("Attic window", d, i => $"at {F(d.Roof.Dormers[i].Along)} m");
        if (_item >= d.Roof.Dormers.Count) return;
        int at = _item;
        Num("Along the roof", h => h.Roof.Dormers[at].Along, (h, v) => h.Roof.Dormers[at].Along = Math.Clamp(v, -9f, 9f));
        Num("Width", h => h.Roof.Dormers[at].Width, (h, v) => h.Roof.Dormers[at].Width = Math.Clamp(v, 0.9f, 2.6f));
    }

    private static readonly (HousePartKind, string)[] PartKinds =
    [
        (HousePartKind.Porch, "porch roof"), (HousePartKind.Bay, "bay window"), (HousePartKind.Sign, "hanging sign"), (HousePartKind.Turret, "corner turret"), (HousePartKind.Chimney, "chimney"),
        (HousePartKind.Bricks, "bare bricks"), (HousePartKind.Steps, "outside steps"), (HousePartKind.Balcony, "balcony"), (HousePartKind.Clock, "clock"), (HousePartKind.Buttress, "buttress"),
        (HousePartKind.Belfry, "roof tower"),
    ];

    private void PartRows(HouseDesign d)
    {
        string NameOf(HousePart p) => PartKinds.First(k => k.Item1 == p.Kind).Item2;
        Item("Extra", d, i => NameOf(d.Parts[i]));
        if (_item >= d.Parts.Count) return;
        int at = _item;
        HousePart Of(HouseDesign h) => h.Parts[at];
        var kind = d.Parts[at].Kind;
        bool roof = HouseDesigns.OnRoof(kind), leads = kind is HousePartKind.Steps or HousePartKind.Balcony;
        Pick("Kind", h => Of(h).Kind, (h, v) => h.Parts[at] = HouseDesigns.NewPart(v, h), PartKinds);
        int cachedRev = -1;
        string cachedFits = "";
        _rows.Add(new("Fits", () =>
        {
            if (Building is not { } b) return "";
            if (cachedRev != _revision)
            {
                cachedRev = _revision;
                if (Part(b.House) is not { } now || at >= now.Parts.Count) cachedFits = "";
                else if (now.Floors.Count == 1 && (leads || kind == HousePartKind.Turret)) cachedFits = "needs an upper floor";
                else cachedFits = Built().Parts.Count > Built(h => h.Parts.RemoveAt(at)).Parts.Count ? "yes" : "something stands there: left out";
            }
            return cachedFits;
        }));
        if (!roof && kind != HousePartKind.Buttress) FloorRow(h => Of(h).Floor, (h, v) => Of(h).Floor = v);
        if (kind == HousePartKind.Sign || kind >= HousePartKind.Bricks && !roof) Pick("Wall", h => Of(h).Side, (h, v) => Of(h).Side = v, Sides);
        if (kind != HousePartKind.Turret) Num(roof ? "To the right" : "Along the wall", h => Of(h).Along, (h, v) => Of(h).Along = Math.Clamp(v, -9f, 9f));
        if (roof) Num("To the street", h => Of(h).Forward, (h, v) => Of(h).Forward = Math.Clamp(v, -8f, 8f));
        if (kind == HousePartKind.Buttress) Num("Height", h => Of(h).Up, (h, v) => Of(h).Up = Math.Clamp(v, 1f, 30f));
        else if (!leads) Num(roof ? "Over the walls" : kind == HousePartKind.Clock ? "Middle over the floor" : "Over the floor", h => Of(h).Up, (h, v) => Of(h).Up = Math.Clamp(v, -0.6f, 9f));
        if (kind is not (HousePartKind.Sign or HousePartKind.Chimney)) Num("Width", h => Of(h).Width, (h, v) => Of(h).Width = Math.Clamp(v, 0.4f, 12f));
        if (kind is HousePartKind.Bay or HousePartKind.Turret or HousePartKind.Chimney or HousePartKind.Bricks or HousePartKind.Belfry) Num("Height", h => Of(h).Height, (h, v) => Of(h).Height = Math.Clamp(v, 0.25f, 9f));
        if (kind is HousePartKind.Porch or HousePartKind.Bay or HousePartKind.Balcony or HousePartKind.Buttress) Num("Sticks out", h => Of(h).Out, (h, v) => Of(h).Out = Math.Clamp(v, 0.3f, 2.5f));
        if (kind == HousePartKind.Steps)
        {
            Num("Curve", h => Of(h).Curve, (h, v) => Of(h).Curve = Math.Clamp(v, 0f, 100f), "deg");
            _rows.Add(PropertyTable.Row.Flag("Go down to the", () => at < Part(Building!.House).Parts.Count && Of(Part(Building!.House)).ToLeft, v => Set(h => Of(h).ToLeft = v), "left", "right"));
        }
        if (kind is not (HousePartKind.Turret or HousePartKind.Belfry)) return;
        if (kind == HousePartKind.Turret) Num("Roof radius", h => Of(h).Out, (h, v) => Of(h).Out = Math.Clamp(v, 1f, 4f));
        else Num("Roof overhang", h => Of(h).Out, (h, v) => Of(h).Out = Math.Clamp(v, 0.05f, 0.6f));
        Num("Roof height", h => Of(h).Peak, (h, v) => Of(h).Peak = Math.Clamp(v, 0.8f, 12f));
        Pick("Window tops", h => Of(h).Top, (h, v) => Of(h).Top = v, Tops);
    }

    private void ColourRows(SettlementBuildingPrototype b)
    {
        string none = _wing >= 0 ? AsMain : TownPicks;
        void Colour(string name, HousePalette.Entry[] from, Func<HouseDesign, string> get, Action<HouseDesign, string> set) =>
            _rows.Add(PropertyTable.Row.Of(name, () => get(Part(b.House)).Length == 0 ? none : get(Part(b.House)), () => from.Select(e => e.Name).Prepend(none).ToList(),
                v => Set(h => set(h, v == none ? string.Empty : v))));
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
        Town("Plot width", () => b.Footprint.X, v => b.Footprint = b.Footprint with { X = Math.Clamp(v, 4f, 40f) }, "m");
        Town("Plot depth", () => b.Footprint.Y, v => b.Footprint = b.Footprint with { Y = Math.Clamp(v, 4f, 40f) }, "m");
    }

    private static bool Same(ImmutableSortedDictionary<string, string> a, ImmutableSortedDictionary<string, string> b) =>
        ReferenceEquals(a, b) || a.Count == b.Count && a.All(p => b.GetValueOrDefault(p.Key) == p.Value);
}
