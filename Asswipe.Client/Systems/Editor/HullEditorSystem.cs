using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Craft;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Craft;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Drives the "HullEditor" screen (Editor Selector > Hull Editor): pick a hull, pick a stamp such as a hatch or a wheelhouse, and click
/// where it goes. What is stamped can be dragged over the hull, resized, copied and taken out.
///
/// <para>Save writes an entity (<see cref="HullFiles"/>) that the Factory Floor and the spawn menu have right away.</para>
/// Runs at Main / -60 like the other editors.
/// </summary>
public sealed partial class HullEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public const string ScreenId = "HullEditor";
    private const string Prefix = "hull:", SliderAction = Prefix + "slide:", NewAction = Prefix + "new:", StampAction = Prefix + "stamp:", GroupAction = Prefix + "group:";
    private const string SliderWidget = "PlantSliderRow", StampWidget = "HullStampButton";
    private const int StampsInRow = 2, MostStampRows = 6;
    private const float PersonTall = 1.8f, DragPixels = 4f, TurnStep = 15f, FurthestView = 120f;
    private static readonly Vector3D<double> StagePlace = new(0.0, 7400.0, 0.0);
    private static readonly string[] PlateKinds = ["Plating", "Open", "Glass", "Hatch", "Turret ring", "Gun mount"];
    private static readonly string[] FillKinds = ["Keep the plating", "Hole", "Glass", "Hatch or door", "Bars"], FloorKinds = ["Floor", "Open below", "Glass floor", "Floor hatch", "Floor grate"];
    private static readonly string[] ShapeKinds = ["Square", "Round", "Arch"];
    private static readonly Vector4 SelectColor = new(1f, 0.88f, 0.20f, 1f), GhostColor = new(0.35f, 1f, 0.5f, 1f), LooseColor = new(1f, 0.3f, 0.2f, 1f), RulerColor = new(1f, 0.78f, 0.25f, 0.9f);

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    private EditorViewport _view = null!;
    private EditorDropdowns _drops = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null, _stage = Entity.Null;
    private readonly Dictionary<string, Entity> _widgets = new();
    private readonly List<(Entity Row, Func<(float Value, string Text)> Show)> _sliders = [];
    private readonly Dictionary<string, Action<float>> _slides = new();
    private readonly List<Entity> _palette = [];
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();
    private List<string> _hulls = [];
    private List<HullStampPrototype> _designs = [];
    private string _group = string.Empty, _loaded = string.Empty, _status = string.Empty, _rowsFor = string.Empty, _name = string.Empty;
    private bool _uiStale, _changed;
    private (HullCage? Cage, int Revision, string Text) _written;
    private readonly UnsavedGuard _leaveGuard = new();
    private readonly HullPointMover _points = new();

    /// <summary>What a click stamps into the hull next.</summary>
    private HullStampPrototype? _armed;
    /// <summary>The stamp that follows the mouse: while the button is down, or for a copy until the next click.</summary>
    private int _carried;
    private bool _carriedFree, _carriedMoves;
    private Vector2 _pressedAt, _grip;
    /// <summary>How level something has to be for a house to stand on it, and how many letters of the status fit on a line.</summary>
    private const float StandsOn = 0.5f;
    private const int StatusLetters = 40;
    private HullCage? _without;

    /// <summary>What is being edited. Null while the screen is closed.</summary>
    public HullCage? Cage => _stage.IsAlive() ? _stage.Get<HullCageComponent>().Cage : null;
    /// <summary>The stamp that is picked, or null.</summary>
    public HullStamp? Picked => Cage?.Stamps.Find(s => s.Id == _pickedStamp);
    /// <summary>The plate of the hull that is picked, or null.</summary>
    public HullFace? Plate => Cage is { } c && _pickedFace >= 0 && _pickedFace < c.Faces.Count ? c.Faces[_pickedFace] : null;
    private int _pickedStamp, _pickedFace = -1;

    public EditorViewport View => _view;
    public string StatusText => _status;
    public bool Changed => _changed;
    public IReadOnlyList<HullStampPrototype> Designs => _designs;

    private EditorUndo? _edits;
    /// <summary>What Ctrl+Z takes back.</summary>
    public EditorUndo Edits => _edits ??= new EditorUndo(() => [Written()], was => Show(CraftDesign.DeserializeHull((string)was[0]!)!), SetStatus);

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, StagePlace, "EditorOverlayDot") { MaxDistance = FurthestView };
        _drops = new EditorDropdowns(Proto, _interaction, "hull");
        _drops.Add("hull", "HullLabel", () => _hulls, () => _hulls.IndexOf(_loaded), i => _leaveGuard.Switch(_changed, _hulls[i], SetStatus, Load));
        _drops.Add("shape", "ShapeLabel", () => ShapeKinds, () => (int)(Picked?.Shape ?? 0), i => Change(s => s.Shape = (HullStampShape)i));
        _drops.Add("fill", "FillLabel", () => Plate != null ? PlateKinds : Picked?.IsHouse == true ? FloorKinds : FillKinds, () => Plate != null ? (int)Plate.Sector : (int)(Picked?.Fill ?? 0), SetFill);
        _drops.Add("paint", "PaintLabel", () => HullMaterials.Paints, () => Picked?.Paint ?? Plate?.MaterialSlot ?? -1, SetPaint);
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
        Keys();
        Mouse();
        _view.UpdateCamera();
        Edits.Update(_carriedFree);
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
        foreach (string name in new[] { "StatusLabel", "HullLabel", "NameInput", "StampList", "StampHint", "PickedLabel", "SliderList", "ShapeLabel", "FillLabel", "PaintLabel", "StampButtons", "MirrorButton", "RoofButton", "PointsButton", "InfoLabel", "ChoiceRow", "DeckButton", "HelpLabel" })
            _widgets[name] = Proto.FindWidget(root, name);
        _drops.Attach(root);
        _designs = [.. Proto.EnumeratePrototypes<HullStampPrototype>().OrderBy(d => d.Order).ThenBy(d => d.ID, StringComparer.Ordinal)];
        _hulls = HullFiles.All(Proto);
        _view.PlaceStage(StagePlace);
        _view.EnsureCamera();
        (_view.Yaw, _view.Pitch) = (0.8f, 0.45f);
        _stage = SpawnEntity();
        AddComponent(_stage, new TransformComponent { Position = _view.Origin, Scale = Vector3.One, Rotation = Quaternion.Identity, WorldMatrix = Matrix4X4.CreateTranslation(_view.Origin) });
        AddComponent(_stage, new HullCageComponent { Collide = true, Cage = new HullCage() });
        ShowGroup(_designs.FirstOrDefault()?.Group ?? string.Empty);
        if (_loaded.Length > 0 && _hulls.Contains(_loaded)) Load(_loaded);
        else New("ShipHull");
    }

    private void Detach()
    {
        if (_stage.IsAlive()) DespawnEntity(_stage);
        _view.Close();
        _drops.Detach();
        _widgets.Clear();
        _sliders.Clear();
        _palette.Clear();
        _points.Turn(false);
        _root = _overlay = _stage = Entity.Null;
        (_rowsFor, _written, _changed) = (string.Empty, default, false);
        LetGo();
        Edits.Reset();
    }

    /// <summary>Opens the hull of an entity. What wasn't saved is gone.</summary>
    public void Load(string id)
    {
        if (HullFiles.Load(Proto, id) is not { } cage) { SetStatus($"There is no hull {id}."); return; }
        _loaded = id;
        Start(cage, HullFiles.IsOwn(id) ? id : FreeName(id));
        SetStatus($"{id} is loaded.");
    }

    /// <summary>Starts a new hull from one of the presets of <see cref="CraftDesign.CreateHullPreset"/>.</summary>
    public void New(string preset)
    {
        _loaded = string.Empty;
        Start(CraftDesign.CreateHullPreset(preset), FreeName("My" + preset));
        SetStatus("Pick a stamp on the left and click the hull.");
    }

    private string FreeName(string like)
    {
        int number = 1;
        while (Proto.HasEntityPrototype($"{like}{number}")) number++;
        return $"{like}{number}";
    }

    private void Start(HullCage cage, string name)
    {
        LetGo();
        Show(cage);
        Edits.Reset();
        _changed = false;
        SetText("NameInput", _name = name);
        LookAtAll();
    }

    private void Show(HullCage cage)
    {
        _stage.Get<HullCageComponent>().Cage = cage;
        // The mesh and the lids go by the number, and another hull could have the same one.
        cage.Revision = ++_shown * 100_000;
        if (Picked == null) _pickedStamp = 0;
        if (Plate == null) _pickedFace = -1;
        (_without, _rowsFor, _uiStale) = (null, string.Empty, true);
    }
    private int _shown;

    private void LookAtAll()
    {
        if (Cage is not { } cage) return;
        cage.ComputeMassProperties(out _, out _, out var low, out var high);
        _view.Frame((low + high) * 0.5f, MathF.Max(0.5f, (high - low).Length() * 0.5f) * 0.95f);
    }

    /// <summary>The hull as it is saved.</summary>
    private string Written()
    {
        if (Cage is not { } cage) return string.Empty;
        if (_written.Cage != cage || _written.Revision != cage.Revision) _written = (cage, cage.Revision, CraftDesign.SerializeHull(cage));
        return _written.Text;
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
        if (Cage is not { } cage) return;
        _uiStale = true;
        if (_drops.TryHandle(action, widget, text)) return;
        if (action.StartsWith(NewAction, StringComparison.Ordinal)) { _leaveGuard.Switch(_changed, action[NewAction.Length..], SetStatus, New); return; }
        if (action.StartsWith(StampAction, StringComparison.Ordinal)) { Arm(action[StampAction.Length..]); return; }
        if (action.StartsWith(GroupAction, StringComparison.Ordinal)) { ShowGroup(action[GroupAction.Length..]); return; }
        switch (action)
        {
            case Prefix + "mirror": Change(s => s.Mirror = !s.Mirror); break;
            case Prefix + "roof": Change(s => s.Roof = !s.Roof); break;
            case Prefix + "remove": Remove(); break;
            case Prefix + "copy": Copy(); break;
            case Prefix + "points":
                _points.Turn(!_points.On);
                LetGo();
                Pick(0, -1);
                SetStatus(_points.On ? "Click an orange corner of the hull and drag its arrows." : "");
                break;
            case Prefix + "deck": HullStamping.SetDeck(cage, !HullStamping.HasOpenDeck(cage)); break;
            case Prefix + "whole": Pick(0, -1); break;
            case Prefix + "frame": LookAtAll(); break;
            case Prefix + "revert": if (_loaded.Length > 0) Load(_loaded); else if (Edits.CanUndo) { while (Edits.CanUndo) Edits.Undo(); } break;
            case Prefix + "save": Save((text.Length > 0 ? text : GetText("NameInput")).Trim()); break;
        }
        void Remove()
        {
            if (Picked is not { } stamp) return;
            HullStamping.Remove(cage, stamp.Id);
            LetGo();
            Pick(0, -1);
            SetStatus($"{stamp.Name} is gone.");
        }
        void Copy()
        {
            if (Picked is not { } stamp) return;
            var made = HullStamping.Copy(cage, stamp);
            Pick(made.Id, -1);
            Carry(made.Id, free: true);
            SetStatus($"Click where the other {stamp.Name.ToLowerInvariant()} goes.");
        }
    }

    /// <summary>Sets one of the numbers of what is picked.</summary>
    public bool Slide(string id, float value)
    {
        if (_rowsFor != RowsKey()) RefreshUi();
        if (!_slides.TryGetValue(id, out var set)) return false;
        set(value);
        Cage!.MarkDirty();
        return _uiStale = true;
    }

    private void Change(Action<HullStamp> how)
    {
        if (Picked is not { } stamp) return;
        how(stamp);
        Cage!.MarkDirty();
        _uiStale = true;
    }

    private void SetFill(int index)
    {
        if (Plate is { } plate) Cage!.SetFaceSector(_pickedFace, (HullSectorKind)index);
        else Change(s => s.Fill = (HullStampFill)index);
        _uiStale = true;
    }

    private void SetPaint(int index)
    {
        if (Plate != null) Cage!.PaintFace(_pickedFace, index);
        else Change(s => s.Paint = index);
        _uiStale = true;
    }

    // =====================================================================================================
    // Stamping
    // =====================================================================================================

    /// <summary>The next click on the hull stamps this into it.</summary>
    public void Arm(string id)
    {
        LetGo();
        _points.Turn(false);
        _armed = _designs.Find(d => d.ID == id);
        if (_armed != null) SetStatus($"Click the hull to stamp a {_armed.Name.ToLowerInvariant()} into it. Esc stops.");
    }

    /// <summary>Stamps what was picked in the list where a line meets the hull.</summary>
    public HullStamp? StampAlong(Vector3D<double> from, Vector3 way)
    {
        if (_armed is not { } design || Cage is not { } cage) return null;
        var met = Meets(cage, from, way);
        if (met is { } wall && !Stands(design.Stamp, wall))
        {
            SetStatus($"A {design.Name.ToLowerInvariant()} needs something level to stand on.");
            return null;
        }
        if (met is not { } pick || HullStamping.Put(cage, design, pick, id => _designs.Find(d => d.ID == id)) is not { } made)
        {
            SetStatus("It has to go on the hull.");
            return null;
        }
        Pick(made.Id, -1);
        SetStatus($"{design.Name} stamped in. Drag it to move it.");
        return made;
    }

    private HullPick? Meets(HullCage cage, Vector3D<double> from, Vector3 way) => HullCageMesher.SharedShell(cage).Pick((from - _view.Origin).ToFloat(), way);

    /// <summary>Picks what a line meets first.</summary>
    public void PickAlong(Vector3D<double> from, Vector3 way)
    {
        if (Cage is not { } cage) return;
        if (Meets(cage, from, way) is not { } pick) Pick(0, -1);
        else if (pick.Key != 0) Pick(HullShell.IdOf(pick.Key), -1);
        else Pick(0, pick.Face);
    }

    private void Pick(int stamp, int face)
    {
        (_pickedStamp, _pickedFace, _uiStale) = (stamp, face, true);
        _drops.Close();
    }

    private void Carry(int id, bool free)
    {
        (_carried, _carriedFree, _carriedMoves, _pressedAt, _grip) = (id, free, free, Input.MousePosition, Vector2.Zero);
        // It doesn't jump so that its middle is under the mouse.
        if (!free && Placed(id) is { } placed && EditorViewport.TryProject(World(placed.Center), out var at)) _grip = at - _pressedAt;
        _without = null;
    }

    private void LetGo() => (_armed, _carried, _carriedFree, _without) = (null, 0, false, null);

    /// <summary>Moves a stamp to where a line meets the rest of the hull.</summary>
    public bool MoveAlong(int id, Vector3D<double> from, Vector3 way)
    {
        if (Cage is not { } cage || cage.Stamps.Find(s => s.Id == id) is not { } stamp) return false;
        if (_without == null)
        {
            _without = CraftDesign.DeserializeHull(Written())!;
            HullStamping.Remove(_without, id);
        }
        if (Meets(_without, from, way) is not { } pick) return false;
        // A house on the deck doesn't slip off it and hang on the side.
        if (stamp.Out.Y > StandsOn && !Stands(stamp, pick)) return false;
        if (!HullStamping.Move(cage, stamp, pick)) return false;
        return _uiStale = true;
    }

    /// <summary>A house needs something level. On a wall it would lie on its side.</summary>
    private static bool Stands(HullStamp stamp, in HullPick on) => !stamp.IsHouse || on.Normal.Y > StandsOn;

    /// <summary>A mirrored stamp is there twice. The first one is the one with its own numbers.</summary>
    private PlacedStamp? Placed(int id) => Cage is { } cage ? HullCageMesher.SharedShell(cage).Placed.Find(p => p.Stamp.Id == id) : null;

    private Vector3D<double> World(Vector3 at) => _view.Origin + at.ToDouble();

    private void Mouse()
    {
        if (Cage is not { } cage) return;
        bool free = !Input.IsMouseCapturedByUi && !_drops.IsOpen;
        if (_points.On)
        {
            int before = cage.Revision;
            _points.Update(cage, _view.Origin, _view.Camera.Get<TransformComponent>().Position, free);
            if (cage.Revision != before) _uiStale = true;
            return;
        }
        bool pressed = free && Input.IsMouseButtonPressed(MouseButton.Left);
        if (_carried != 0)
        {
            if (!_carriedMoves && Vector2.Distance(Input.MousePosition, _pressedAt) > DragPixels) _carriedMoves = true;
            if (_carriedMoves && free && EditorViewport.TryRay(Input.MousePosition + _grip, out var o, out var w)) MoveAlong(_carried, o, w);
            if (_carriedFree ? pressed : !Input.IsMouseButtonDown(MouseButton.Left)) LetGo();
            return;
        }
        if (!pressed || !EditorViewport.TryMouseRay(out var from, out var way)) return;
        if (_armed != null)
        {
            // With Shift the same one can be stamped again.
            if (StampAlong(from, way) != null && !Input.IsKeyDown(Key.ShiftLeft)) _armed = null;
            return;
        }
        PickAlong(from, way);
        if (Picked != null) Carry(_pickedStamp, free: false);
    }

    private void Keys()
    {
        if (Input.IsKeyPressed(Key.Escape) && (_armed != null || _carriedFree))
        {
            // A copy that was never put down goes away again.
            if (_carriedFree) Handle(Prefix + "remove");
            LetGo();
            SetStatus("");
        }
        if (Input.IsKeyPressed(Key.Delete)) Handle(Prefix + "remove");
        float turn = (Input.IsKeyPressed(Key.E) ? TurnStep : 0f) - (Input.IsKeyPressed(Key.Q) ? TurnStep : 0f);
        if (turn != 0f) Change(s => s.Turn = MathF.IEEERemainder(s.Turn + turn, 360f));
    }

    // =====================================================================================================
    // Saving
    // =====================================================================================================

    /// <summary>Saves the hull under a name. Another name than the loaded one makes a new hull.</summary>
    public bool Save(string id)
    {
        if (Cage is not { } cage) return false;
        if (!PrototypeFileWriter.IsValidId(id) || !char.IsUpper(id[0])) { SetStatus("Start the name with a capital. Letters and digits only, no spaces."); return false; }
        if (Proto.HasEntityPrototype(id) && !string.Equals(id, _loaded, StringComparison.OrdinalIgnoreCase)) { SetStatus($"There already is a {id}. Load it to change it."); return false; }
        if (string.Equals(id, _loaded, StringComparison.OrdinalIgnoreCase))
        {
            id = _loaded;
            if (!HullFiles.IsOwn(id)) { SetStatus($"{id} comes with the game. Give yours another name."); return false; }
        }
        try
        {
            string path = HullFiles.Save(Proto, id, _loaded, cage);
            _loaded = _name = id;
            _hulls = HullFiles.All(Proto);
            SetText("NameInput", id);
            Edits.Saved();
            _changed = false;
            SetStatus($"Saved in {Path.GetFileName(path)}. It is in the Factory Floor now.");
            return true;
        }
        catch (Exception ex)
        {
            LogError($"Saving hull '{id}' failed: {ex.Message}");
            SetStatus($"Not saved: {ex.Message}");
            return false;
        }
    }

    // =====================================================================================================
    // The view
    // =====================================================================================================

    private void Draw()
    {
        if (!_overlay.IsAlive() || Cage is not { } cage) return;
        _view.BeginDots(_overlay);
        var pen = _view.Pen;
        var size = HullSliders.Size(cage);
        // A post as tall as a person, beside the hull.
        var foot = World(new Vector3(size.X * 0.5f + 1f, cage.Vertices.Count > 0 ? cage.Vertices.Min(v => v.Position.Y) : 0f, 0f));
        pen.Line(foot, foot + new Vector3D<double>(0, PersonTall, 0), RulerColor, 2.5f);
        foreach (float y in new[] { 0f, PersonTall }) pen.Line(foot + new Vector3D<double>(-0.1, y, 0), foot + new Vector3D<double>(0.1, y, 0), RulerColor, 2.5f);

        if (_points.On) _points.Draw(pen, cage, _view.Origin, _view.Camera.Get<TransformComponent>().Position);
        foreach (var placed in HullCageMesher.SharedShell(cage).Placed)
            if (placed.Loose) Outline(placed, LooseColor, 2f);
            else if (placed.Stamp.Id == _pickedStamp) Outline(placed, SelectColor, 2.2f);
        if (Plate is { } plate)
            for (int i = 0; i < plate.Vertices.Length; i++)
                pen.Line(World(cage.Vertices[plate.Vertices[i]].Position), World(cage.Vertices[plate.Vertices[(i + 1) % plate.Vertices.Length]].Position), SelectColor, 2.5f);

        // Where it would go.
        if (_armed is { } design && !Input.IsMouseCapturedByUi && EditorViewport.TryMouseRay(out var from, out var way) && Meets(cage, from, way) is { } pick && Stands(design.Stamp, pick))
        {
            var (at, facing) = (pick.Point, design.Stamp.IsHouse ? Vector3.UnitY : pick.Normal);
            var up = HullShell.UpOn(facing);
            Outline(new PlacedStamp { Stamp = design.Stamp, Center = at, Out = facing, Up = up, Right = Vector3.Cross(up, facing), Outline = design.Stamp.Outline() }, GhostColor, 2.5f);
        }
    }

    private void Outline(PlacedStamp placed, Vector4 color, float wide)
    {
        int n = placed.Outline.Count;
        float rise = placed.Stamp.Rise, top = 1f - placed.Stamp.Taper;
        for (int i = 0; i < n; i++)
        {
            Vector2 a = placed.Outline[i], b = placed.Outline[(i + 1) % n];
            _view.Pen.Line(World(placed.At(a, 0.01f)), World(placed.At(b, 0.01f)), color, wide);
            if (rise <= 0f) continue;
            _view.Pen.Line(World(placed.At(a * top, rise)), World(placed.At(b * top, rise)), color, wide);
            if (n == 4 || i % 4 == 0) _view.Pen.Line(World(placed.At(a)), World(placed.At(a * top, rise)), color, wide);
        }
    }

    // =====================================================================================================
    // The panels
    // =====================================================================================================

    /// <summary>Lists the stamps of a group.</summary>
    private void ShowGroup(string group)
    {
        _group = group;
        foreach (var made in _palette) Proto.DespawnWidget(made);
        _palette.Clear();
        var list = _widgets.GetValueOrDefault("StampList");
        if (!list.IsAlive()) return;
        Entity row = Entity.Null;
        int count = 0;
        void Button(string text, string action)
        {
            if (count++ % StampsInRow == 0) _palette.Add(row = Proto.SpawnWidget("HRow", parent: list));
            var made = Proto.SpawnWidget(StampWidget, parent: row);
            SetText(made, text);
            made.Get<WidgetClickActionComponent>().Action = action;
        }
        foreach (string other in _designs.Select(d => d.Group).Distinct()) Button(other == group ? $"[ {other} ]" : other, GroupAction + other);
        count = 0;
        foreach (var design in _designs.Where(d => d.Group == group).Take(StampsInRow * MostStampRows)) Button(design.Name, StampAction + design.ID);
    }

    /// <summary>The rows are made anew when this changes.</summary>
    private string RowsKey() => Picked is { } s ? $"stamp {s.Id} {s.IsHouse} {s.Shape} {s.Fill} {s.Roof} {s.RimWidth > 0f}" : Plate != null ? $"plate {_pickedFace}" : "hull";

    private void MakeRows()
    {
        _rowsFor = RowsKey();
        foreach (var (row, _) in _sliders) Proto.DespawnWidget(row);
        _sliders.Clear();
        _slides.Clear();
        void Rows<T>(HullSlider<T>[] all, T of)
        {
            foreach (var s in all)
            {
                if (s.When?.Invoke(of) == false) continue;
                var row = Proto.SpawnWidget(SliderWidget, parent: _widgets["SliderList"]);
                SetText(Proto.FindWidget(row, "Name"), s.Label);
                var slider = Proto.FindWidget(row, "Slider");
                if (slider.IsAlive())
                {
                    ref var bar = ref slider.Get<WidgetSliderComponent>();
                    (bar.Action, bar.Min, bar.Max, bar.Step) = (SliderAction + s.Id, s.Min, s.Max, s.Step);
                }
                _sliders.Add((row, () => (s.Get(of), s.Show(of))));
                _slides[s.Id] = v => s.Set(Cage!, of, Math.Clamp(v, s.Min, s.Max));
            }
        }
        if (Picked is { } stamp) Rows(HullSliders.OfStamp, stamp);
        else if (Plate is { } plate) Rows(HullSliders.OfPlate, plate);
        else Rows(HullSliders.OfHull, Cage!);
    }

    private void RefreshUi()
    {
        _uiStale = false;
        if (Cage is not { } cage || _widgets.Count == 0) return;
        if (_rowsFor != RowsKey()) MakeRows();
        foreach (var (row, show) in _sliders)
        {
            if (!row.IsAlive()) continue;
            var (value, text) = show();
            SetText(Proto.FindWidget(row, "Value"), text);
            var slider = Proto.FindWidget(row, "Slider");
            if (slider.IsAlive() && !slider.Get<WidgetSliderComponent>().IsSliding) slider.Get<WidgetSliderComponent>().Value = value;
        }
        var (picked, plate) = (Picked, Plate);
        SetText("StatusLabel", Wrapped(_status));
        SetText("HullLabel", (_loaded.Length > 0 ? _loaded : "New hull") + (_changed ? " *" : ""));
        SetText("PickedLabel", picked != null ? picked.Name : plate != null ? "Plate of the hull" : "The whole hull");
        SetText("ShapeLabel", $"Shape: {ShapeKinds[(int)(picked?.Shape ?? 0)]}");
        SetText("FillLabel", plate != null ? PlateKinds[(int)plate.Sector] : picked == null ? "" : (picked.IsHouse ? FloorKinds : FillKinds)[(int)picked.Fill]);
        int paint = picked?.Paint ?? plate?.MaterialSlot ?? 0;
        SetText("PaintLabel", $"Paint: {HullMaterials.Paints[Math.Clamp(paint, 0, HullMaterials.Paints.Length - 1)]}");
        SetText("MirrorButton", picked?.Mirror == true ? "Both sides: on" : "Both sides: off");
        SetText("RoofButton", picked?.Roof == true ? "Roof: on" : "Roof: off");
        SetText("PointsButton", _points.On ? "Done reshaping" : "Reshape the hull");
        SetText("DeckButton", HullStamping.HasOpenDeck(cage) ? "Close the deck" : "Open the deck");
        Visible("DeckButton", picked == null && plate == null);
        Visible("ChoiceRow", picked != null || plate != null);
        Visible("PaintLabel", picked != null || plate != null);
        Visible("ShapeLabel", picked != null);
        Visible("StampButtons", picked != null);
        Visible("RoofButton", picked?.IsHouse == true);
        cage.ComputeMassProperties(out float mass, out _, out _, out _);
        int loose = HullStamping.Loose(cage).Count();
        SetText("InfoLabel", $"{mass / 1000f:0.0} t, {cage.Stamps.Count} stamps" + (loose > 0 ? $"\n{loose} in red: not on the hull, so left out" : ""));
    }

    /// <summary>In lines that fit the panel, since a label doesn't break them itself.</summary>
    private static string Wrapped(string text)
    {
        var lines = new System.Text.StringBuilder();
        int used = 0;
        foreach (string word in text.Split(' '))
        {
            if (used > 0 && used + 1 + word.Length > StatusLetters) { lines.Append('\n'); used = 0; }
            else if (used > 0) { lines.Append(' '); used++; }
            lines.Append(word);
            used += word.Length;
        }
        return lines.ToString();
    }

    private void SetStatus(string text)
    {
        _status = text;
        _uiStale = true;
        if (text.Length > 0) LogInfo(text);
    }

    private void Visible(string name, bool visible)
    {
        if (_widgets.TryGetValue(name, out var widget) && widget.IsAlive()) widget.Get<WidgetComponent>().Visible = visible;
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
