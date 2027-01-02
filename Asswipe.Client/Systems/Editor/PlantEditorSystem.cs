using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Foliage.Plants;
using Asswipe.Client.Systems.Ground;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Ground;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Editor;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Nature;
using Asswipe.Shared.Prototypes.Nature;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Drives the "PlantEditor" screen (Editor Selector > Plant Editor): grows a plant from its <see cref="PlantDesignPrototype"/> and
/// grows it anew with every slider that is moved.
///
/// <para>Save writes the plant with the species that is scattered and the entity that is put down (<see cref="PlantFiles"/>). The
/// planet that is loaded shows it right away.</para>
/// Runs at Main / -60 like the other editors.
/// </summary>
public sealed partial class PlantEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;
    [Dependency] private FoliageRenderSystem _foliage = default!;
    [Dependency] private FoliageColliderSystem _solids = default!;

    public const string ScreenId = "PlantEditor";
    private const string Prefix = "plt:", SliderAction = Prefix + "slide:", ColorAction = Prefix + "color:", NewAction = Prefix + "new:";
    private const string RowWidget = "PlantSliderRow";
    /// <summary>The plant on the stage. It is no prototype, so no planet grows it.</summary>
    private const string Draft = "PlantEditorDraft";
    private const float DraftSeenFrom = 400f;
    private static readonly Vector3D<double> StagePlace = new(0.0, 7200.0, 0.0);
    private static readonly string[] ColorSliders = ["Hue", "Strength", "Brightness"];
    private static readonly Vector4 GroundColor = new(0.55f, 0.55f, 0.50f, 0.55f), RulerColor = new(1f, 0.78f, 0.25f, 0.9f);
    private const float PersonTall = 1.8f;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    private EditorViewport _view = null!;
    private EditorDropdowns _drops = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null, _stage = Entity.Null;
    private readonly Dictionary<string, Entity> _widgets = new();
    private readonly Dictionary<string, Entity> _sliderRows = new();
    private readonly Entity[] _colorRows = new Entity[ColorSliders.Length];
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();
    private readonly List<string> _plants = [];
    private List<string> _shapes = [];
    private PlantKind? _rowsOf;
    private int _color;
    private Vector3 _hsv;
    private bool _grown, _changed, _uiStale;
    private string _status = string.Empty, _loaded = string.Empty;
    private readonly UnsavedGuard _leaveGuard = new();

    /// <summary>What is being edited. Null while the screen is closed.</summary>
    public PlantDesignPrototype? Design { get; private set; }
    public GrownPlant? Grown { get; private set; }
    public EditorViewport View => _view;
    public bool Changed => _changed;
    public string StatusText => _status;

    private EditorUndo? _edits;
    /// <summary>What Ctrl+Z takes back.</summary>
    public EditorUndo Edits => _edits ??= new EditorUndo(() => [Design], was => Edit((PlantDesignPrototype)was[0]!), SetStatus);

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, StagePlace, "EditorOverlayDot");
        _drops = new EditorDropdowns(Proto, _interaction, "plt");
        _drops.Add("plant", "PlantLabel", () => _plants, () => _plants.IndexOf(_loaded), i => _leaveGuard.Switch(_changed, _plants[i], SetStatus, Load));
        _drops.Add("leaf", "LeafLabel", () => _shapes, () => _shapes.IndexOf(Design?.Leaf ?? string.Empty), i => { Design!.Leaf = _shapes[i]; _grown = false; });
        _drops.Add("petal", "PetalLabel", () => _shapes, () => _shapes.IndexOf(Design?.Petal ?? string.Empty), i => { Design!.Petal = _shapes[i]; _grown = false; });
        _drops.Add("bark", "BarkLabel", Enum.GetNames<PlantBark>, () => (int)(Design?.Bark ?? 0), i => { Design!.Bark = (PlantBark)i; _grown = false; });
        _drops.Add("color", "ColorLabel", () => [.. PlantColor.All.Select(c => c.Label)], () => _color, i => _color = i);
    }

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            if (_root != Entity.Null) Detach();
            _pending.Clear();
            return;
        }
        if (_root != _screens.CurrentRoot) Attach(_screens.CurrentRoot);

        while (_pending.TryDequeue(out var next)) Handle(next.Action, next.Widget, next.Text);
        if (!_grown) Grow();
        _view.UpdateCamera();
        Edits.Update();
        if (_changed != Edits.Changed) (_changed, _uiStale) = (Edits.Changed, true);
        Draw();
        if (_uiStale) RefreshUi();
        _drops.Sync();
    }

    // =====================================================================================================
    // Opening and closing
    // =====================================================================================================

    private void Attach(Entity root)
    {
        _root = _view.Screen = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _widgets.Clear();
        foreach (string name in new[] { "StatusLabel", "PlantLabel", "SeedLabel", "LeafLabel", "PetalLabel", "BarkLabel", "ColorLabel", "Swatch", "InfoLabel", "NameInput", "SliderList", "ColorList", "KindLabel" })
            _widgets[name] = Proto.FindWidget(root, name);
        _drops.Attach(root);
        for (int i = 0; i < ColorSliders.Length; i++) _colorRows[i] = Row(_widgets["ColorList"], ColorSliders[i], ColorAction + i, 0f, 1f, 0.01f);

        _foliage.ReloadPlantParts();
        _shapes = PlantParts.Shapes();
        ListPlants();
        _view.PlaceStage(StagePlace);
        _view.EnsureCamera();
        _stage = SpawnEntity();
        AddComponent(_stage, new TransformComponent { Position = _view.Origin, Scale = Vector3.One, Rotation = Quaternion.Identity, WorldMatrix = Matrix4X4.CreateTranslation(_view.Origin) });
        AddComponent(_stage, new PlantComponent { Species = Draft });

        string first = _plants.Contains(_loaded) ? _loaded : _plants.FirstOrDefault() ?? string.Empty;
        if (first.Length > 0) Load(first);
        else Start(new PlantDesignPrototype { ID = "Plant1" });
    }

    private void Detach()
    {
        if (_stage.IsAlive()) DespawnEntity(_stage);
        _foliage.Undefine(Draft);
        _view.Close();
        _drops.Detach();
        _widgets.Clear();
        _sliderRows.Clear();
        _rowsOf = null;
        _root = _overlay = _stage = Entity.Null;
        (Design, Grown, _changed) = (null, null, false);
        Edits.Reset();
    }

    private void ListPlants()
    {
        _plants.Clear();
        _plants.AddRange(Proto.EnumeratePrototypes<PlantDesignPrototype>().Select(p => p.ID).Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Puts a saved plant on the stage. What wasn't saved is gone.</summary>
    public void Load(string id)
    {
        if (Proto.TryIndex<PlantDesignPrototype>(id) is not { } saved) { SetStatus($"There is no plant {id}."); return; }
        _loaded = id;
        Start(StateCopy.Of(saved));
        SetStatus($"{id} is loaded.");
    }

    /// <summary>Starts a new plant of a kind.</summary>
    public void New(PlantKind kind)
    {
        var all = Proto.EnumeratePrototypes<PlantDesignPrototype>().Where(p => p.Kind == kind).ToList();
        var made = (all.Find(p => p.Starter) ?? all.FirstOrDefault()) is { } from ? StateCopy.Of(from) : new PlantDesignPrototype { Kind = kind };
        int number = 1;
        while (Proto.TryIndex<PlantDesignPrototype>($"{kind}{number}") != null || Proto.HasEntityPrototype($"{kind}{number}")) number++;
        (made.ID, made.Starter, made.Seed) = ($"{kind}{number}", false, made.Seed + number);
        _loaded = string.Empty;
        Start(made);
        SetStatus($"A new {kind.ToString().ToLowerInvariant()}. Save puts it with the others.");
    }

    private void Start(PlantDesignPrototype design)
    {
        Edit(design);
        Edits.Reset();
        _changed = false;
        SetText("NameInput", design.ID);
        Grow();
        LookAtAll();
    }

    private void Edit(PlantDesignPrototype design)
    {
        Design = design;
        (_grown, _uiStale) = (false, true);
    }

    // =====================================================================================================
    // Buttons and sliders
    // =====================================================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev) => Later(ev.Action, ev.Widget, string.Empty);

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev) => Later(ev.Action, ev.Widget, ev.Text);

    private void Later(string action, Entity widget, string text)
    {
        if (action.StartsWith(Prefix, StringComparison.Ordinal)) _pending.Enqueue((action, widget, text));
    }

    [Event]
    public void OnSlider(ref WidgetSliderEvent ev)
    {
        if (ev.Action.StartsWith(SliderAction, StringComparison.Ordinal)) Slide(ev.Action[SliderAction.Length..], ev.Value);
        else if (ev.Action.StartsWith(ColorAction, StringComparison.Ordinal)) Tint(ev.Action[^1] - '0', ev.Value);
    }

    [Event]
    public void OnLeaving(ref UiScreenLeavingEvent ev)
    {
        if (ev.Cancelled || ev.From != ScreenId || !_leaveGuard.Holds(_changed)) return;
        ev.Cancelled = true;
        SetStatus(UnsavedGuard.Message);
    }

    /// <summary>Does what a button does (tests go the same way).</summary>
    public void Handle(string action, Entity widget = default, string text = "")
    {
        if (Design == null) return;
        _uiStale = true;
        if (_drops.TryHandle(action, widget, text)) return;
        if (action.StartsWith(NewAction, StringComparison.Ordinal) && Enum.TryParse(action[NewAction.Length..], true, out PlantKind kind))
        {
            _leaveGuard.Switch(_changed, kind.ToString(), SetStatus, _ => New(kind));
            return;
        }
        switch (action)
        {
            case Prefix + "seed": Design.Seed++; _grown = false; break;
            case Prefix + "seed-back": Design.Seed = Math.Max(1, Design.Seed - 1); _grown = false; break;
            case Prefix + "frame": LookAtAll(); break;
            case Prefix + "revert": if (_loaded.Length > 0) Load(_loaded); else New(Design.Kind); break;
            case Prefix + "save": Save((text.Length > 0 ? text : GetText("NameInput")).Trim()); break;
        }
    }

    /// <summary>Sets one of the numbers.</summary>
    public bool Slide(string id, float value)
    {
        if (Design == null || PlantSlider.Of(Design.Kind).FirstOrDefault(s => s.Id == id) is not { } slider) return false;
        slider.Set(Design, Math.Clamp(value, slider.Min, slider.Max));
        _grown = false;
        return _uiStale = true;
    }

    private void Tint(int channel, float value)
    {
        if (Design == null) return;
        _hsv[channel] = value;
        PlantColor.All[_color].Set(Design, Rounded(PlantColor.FromHsv(_hsv)));
        (_grown, _uiStale) = (false, true);
    }

    /// <summary>As it is in the file, so that a saved colour is the same when it is loaded.</summary>
    private static Vector3 Rounded(Vector3 c) => new(MathF.Round(c.X, 3), MathF.Round(c.Y, 3), MathF.Round(c.Z, 3));

    /// <summary>Saves the plant under a name. Another name than the loaded one makes a new plant.</summary>
    public bool Save(string id)
    {
        if (Design == null) return false;
        if (!PrototypeFileWriter.IsValidId(id)) { SetStatus("A name can have letters, digits, '_', '-' and '.'."); return false; }
        bool same = string.Equals(id, _loaded, StringComparison.OrdinalIgnoreCase);
        bool taken = _plants.Contains(id, StringComparer.OrdinalIgnoreCase)
            || Proto.EntityPrototypeIds.Any(e => string.Equals(e, id, StringComparison.OrdinalIgnoreCase))
            || Proto.EnumeratePrototypes<FoliageSpeciesPrototype>().Any(s => string.Equals(s.ID, id, StringComparison.OrdinalIgnoreCase));
        if (!same && taken) { SetStatus($"There already is a {id}. Load it to change it."); return false; }
        try
        {
            var saved = StateCopy.Of(Design);
            (saved.ID, saved.Starter) = (id, same && saved.Starter);
            var species = PlantFiles.Species(saved, Proto.TryIndex<FoliageSpeciesPrototype>(same ? id : _loaded), Grown);
            string path = PlantFiles.Save(saved, species);
            Proto.RegisterDataPrototype(saved);
            Proto.RegisterDataPrototype(species);
            if (!same) Proto.RegisterEntityText(PlantFiles.Entity(id));
            _foliage.Define(species);
            _solids.Reload();
            Design = StateCopy.Of(saved);
            _loaded = id;
            ListPlants();
            Edits.Saved();
            _changed = false;
            SetStatus($"Saved {id} in {Path.GetFileName(path)}. The spawn menu and biomes can use it.");
            return true;
        }
        catch (Exception ex)
        {
            LogError($"Saving plant '{id}' failed: {ex.Message}");
            SetStatus($"Not saved: {ex.Message}");
            return false;
        }
    }

    // =====================================================================================================
    // The view
    // =====================================================================================================

    private void Grow()
    {
        (_grown, _uiStale) = (true, true);
        var species = PlantFiles.Species(Design!, null);
        // On the stage it is never far away, and its flat pictures take too long to make for every move of a slider.
        (species.ID, species.ImpostorDistance, species.Lod0Distance, species.CastShadows) = (Draft, 0f, DraftSeenFrom, false);
        Grown = _foliage.Define(species, Design!, invalidateScattered: false);
    }

    private void LookAtAll()
    {
        if (Grown == null) return;
        var (low, high) = Grown.Bounds();
        _view.Frame((low + high) * 0.5f, MathF.Max(0.2f, (high - low).Length() * 0.5f) * 0.8f);
    }

    /// <summary>The ground, and a post as tall as a person.</summary>
    private void Draw()
    {
        if (!_overlay.IsAlive() || Grown == null) return;
        var (low, high) = Grown.Bounds();
        float wide = MathF.Max(0.3f, MathF.Max(MathF.Max(-low.X, high.X), MathF.Max(-low.Z, high.Z)));
        _view.BeginDots(_overlay);
        _view.Pen.Circle(_view.Origin, Vector3.UnitX, Vector3.UnitZ, wide, GroundColor, 64, 1.5f);
        var foot = _view.Origin + new Vector3D<double>(wide, 0, 0);
        float tall = MathF.Min(PersonTall, MathF.Max(0.1f, MathF.Ceiling(high.Y * 10f) / 10f));
        _view.Pen.Line(foot, foot + new Vector3D<double>(0, tall, 0), RulerColor, 2.5f);
        foreach (float y in new[] { 0f, tall })
            _view.Pen.Line(foot + new Vector3D<double>(-0.04 * tall, y, 0), foot + new Vector3D<double>(0.04 * tall, y, 0), RulerColor, 2.5f);
        _view.EndDots();
    }

    // =====================================================================================================
    // The panels
    // =====================================================================================================

    private Entity Row(Entity list, string label, string action, float min, float max, float step)
    {
        var row = Proto.SpawnWidget(RowWidget, parent: list);
        SetText(Proto.FindWidget(row, "Name"), label);
        var slider = Proto.FindWidget(row, "Slider");
        if (!slider.IsAlive()) return row;
        ref var bar = ref slider.Get<WidgetSliderComponent>();
        (bar.Action, bar.Min, bar.Max, bar.Step) = (action, min, max, step);
        return row;
    }

    private void SetRow(Entity row, float value, string shown)
    {
        if (!row.IsAlive()) return;
        SetText(Proto.FindWidget(row, "Value"), shown);
        var slider = Proto.FindWidget(row, "Slider");
        if (slider.IsAlive() && !slider.Get<WidgetSliderComponent>().IsSliding) slider.Get<WidgetSliderComponent>().Value = value;
    }

    private void RefreshUi()
    {
        _uiStale = false;
        if (Design is not { } d) return;
        if (_rowsOf != d.Kind)
        {
            foreach (var row in _sliderRows.Values) Proto.DespawnWidget(row);
            _sliderRows.Clear();
            foreach (var s in PlantSlider.Of(d.Kind)) _sliderRows[s.Id] = Row(_widgets["SliderList"], s.Label, SliderAction + s.Id, s.Min, s.Max, s.Step);
            _rowsOf = d.Kind;
        }
        foreach (var s in PlantSlider.Of(d.Kind)) SetRow(_sliderRows[s.Id], s.Get(d), s.Show(d));

        var color = PlantColor.All[_color].Get(d);
        if (Rounded(PlantColor.FromHsv(_hsv)) != color) _hsv = PlantColor.ToHsv(color, _hsv);
        for (int i = 0; i < _colorRows.Length; i++) SetRow(_colorRows[i], _hsv[i], $"{_hsv[i] * 100f:0}");
        if (_widgets.TryGetValue("Swatch", out var swatch) && swatch.IsAlive()) swatch.Get<WidgetPanelComponent>().Color = new Vector4(color, 1f);

        SetText("StatusLabel", _status);
        SetText("PlantLabel", (_loaded.Length > 0 ? _loaded : $"{d.ID} (new)") + (_changed ? " *" : ""));
        SetText("KindLabel", $"Shape of this {d.Kind.ToString().ToLowerInvariant()}");
        SetText("SeedLabel", $"No. {d.Seed}");
        SetText("LeafLabel", $"Leaf: {d.Leaf}");
        SetText("PetalLabel", $"Petal: {d.Petal}");
        SetText("BarkLabel", $"Bark: {d.Bark}");
        SetText("ColorLabel", PlantColor.All[_color].Label);
        if (Grown is { } g) SetText("InfoLabel", $"{g.Bounds().High.Y:0.0} m tall, {g.Triangles:N0} triangles\n{g.StemCount} stems, {g.LeafCount} leaves, {g.BloomCount} flowers");
    }

    private void SetStatus(string text)
    {
        _status = text;
        _uiStale = true;
        if (text.Length > 0) LogInfo(text);
    }

    private string GetText(string name) =>
        _widgets.TryGetValue(name, out var widget) && widget.IsAlive() && widget.Has<WidgetTextComponent>() ? widget.Get<WidgetTextComponent>().Text ?? string.Empty : string.Empty;

    private void SetText(string name, string text)
    {
        if (_widgets.TryGetValue(name, out var widget)) SetText(widget, text);
    }

    private static void SetText(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>()) widget.Get<WidgetTextComponent>().Text = text;
    }
}
