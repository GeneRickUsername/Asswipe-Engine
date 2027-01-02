using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Graphics.Clothing;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Clothing;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Editor;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.YAML;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Drives the "ClothingWorkshop" screen. A figure wears the piece that is open. Soft parts are shaped by numbers, and hard parts come from the models of the
/// game and are put on with the mouse and the <see cref="TransformGizmo"/>. A save writes an entity, and a variant has another entity as its parent and keeps
/// only what is different.
/// </summary>
public sealed class ClothingWorkshopSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private ArmorPieceSystem _pieces = default!;
    [Dependency] private ClothBodySystem _bodies = default!;

    public const string ScreenId = "ClothingWorkshop";
    /// <summary>The figure, unless another one is picked in code.</summary>
    public string Figure = "PlayerEntity";
    private const string NothingWith = "(nothing else)", WholeGarment = "The whole garment";
    /// <summary>A model that is bigger than this is brought down to it when it is put on (m).</summary>
    private const float FirstSize = 0.25f;
    private static readonly Vector4 HardColor = new(1f, 0.78f, 0.25f, 1f);
    private static readonly string[] ModelFiles = [".obj", ".glb", ".gltf", ".fbx"];

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    private EditorViewport _view = null!;
    private EditorDropdowns _drops = null!;
    private PropertyTable _table = null!;
    private ClothingRows _fields = null!;
    private readonly List<PropertyTable.Row> _rows = new();
    private readonly Dictionary<string, Entity> _widgets = new();
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();
    private Entity _root = Entity.Null, _overlay = Entity.Null, _propTable = Entity.Null, _worn = Entity.Null, _with = Entity.Null;

    private readonly List<string> _garments = new(), _hardSources = new();
    private string _id = string.Empty, _part = string.Empty, _withId = string.Empty, _status = string.Empty;
    private bool _hard, _placing, _uiStale = true, _rowsStale = true;
    private string _kind = nameof(SoftKind.Shirt);
    private int _row, _source, _revision;
    private HardShape? _skin;
    private ClothBody? _skinOf;

    public ClothingDraft Draft { get; private set; } = new();
    public TransformGizmo Gizmo { get; } = new() { ShowScale = true, MoveSnap = 0.001f, RotateSnapDegrees = 1f, MinScale = 0.001f };
    public EditorViewport View => _view;
    /// <summary>The piece on the figure.</summary>
    public Entity Worn => _worn;
    public string Loaded => _id;
    public string StatusText => _status;
    public SoftPart? Soft => !_hard ? Draft.Clothing.Soft.GetValueOrDefault(_part) : null;
    public HardPart? Hard => _hard ? Draft.Clothing.Hard.GetValueOrDefault(_part) : null;
    public bool Ready => SkeletonHierarchy.IsAlive(_worn) && Body != null;
    private ClothBody? Body => SkeletonHierarchy.IsAlive(_view.Preview) && _bodies.TrySkin(_view.Preview, out _, out uint mesh) ? _bodies.Of(mesh) : null;

    private readonly UnsavedGuard _leaveGuard = new();
    private EditorUndo? _edits;
    /// <summary>What Ctrl+Z takes back.</summary>
    public EditorUndo Edits => _edits ??= new EditorUndo(() => [Draft], was =>
    {
        Draft = (ClothingDraft)was[0]!;
        Select(_part, _hard);
        Touch();
    }, SetStatus);

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, new Vector3D<double>(0, 5900, 0), "EditorOverlayDot") { MaxDistance = 12f };
        _fields = new ClothingRows(Proto);
        _table = new PropertyTable(Proto, _interaction, "cloth", visibleRows: 15, nameWidth: 186f, valueWidth: 116f);
        _drops = new EditorDropdowns(Proto, _interaction, "cloth");
        _drops.Add("garment", "GarmentLabel", () => _garments, () => _garments.IndexOf(_id), i => _leaveGuard.Switch(Edits.Changed, _garments[i], SetStatus, Load));
        _drops.Add("part", "PartLabel", PartNames, () => _part.Length == 0 ? 0 : 1 + AllParts().FindIndex(p => p == (_part, _hard)), i => Pick(i - 1));
        _drops.Add("kind", "KindLabel", StartNames, () => StartNames().ToList().IndexOf(_kind), i => _kind = StartNames()[i]);
        _drops.Add("source", "SourceLabel", () => _hardSources, () => _source, i => _source = i);
        _drops.Add("with", "WithLabel", () => [NothingWith, .. _garments], () => _withId.Length == 0 ? 0 : 1 + _garments.IndexOf(_withId), i => WearWith(i == 0 ? string.Empty : _garments[i - 1]));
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

        _view.UpdateCamera(blockMouse: Gizmo.Dragging);
        UseMouse();
        Edits.Update(busy: Gizmo.Dragging);
        if (_rowsStale) ListRows();
        Draw();
        if (_uiStale) RefreshUi();
        _drops.Sync();
        _table.Sync(_propTable, _rows, _row);
    }

    // =====================================================================================================
    // Opening and closing
    // =====================================================================================================

    private void Attach(Entity root)
    {
        _root = _view.Screen = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _propTable = Proto.FindWidget(root, "PropTable");
        _widgets.Clear();
        foreach (string name in new[] { "StatusLabel", "GarmentLabel", "PartLabel", "KindLabel", "SourceLabel", "WithLabel", "PlaceButton", "SpaceButton", "NameInput", "PartInput", "HardInput" })
            _widgets[name] = Proto.FindWidget(root, name);
        _drops.Attach(root);
        _view.PlaceStage(new Vector3D<double>(0, 5900, 0));
        _view.EnsureCamera();
        if (!_view.LoadPreview(Figure, out string error)) { SetStatus(error); return; }
        _worn = Spawn();
        ListGarments();
        ListSources();
        if (_garments.Count > 0) Load(_garments[0]);
        else Start(SoftKind.Shirt);
    }

    private void Detach()
    {
        foreach (var e in new[] { _worn, _with })
        {
            if (!SkeletonHierarchy.IsAlive(e)) continue;
            _pieces.Unequip(e);
            DespawnEntity(e);
        }
        _view.Close();
        _drops.Detach();
        _table.Detach();
        _widgets.Clear();
        _root = _overlay = _propTable = _worn = _with = Entity.Null;
        (_placing, _withId) = (false, string.Empty);
    }

    private Entity Spawn()
    {
        var made = SpawnEntity();
        AddComponent(made, new TransformComponent { Scale = Vector3.One });
        AddComponent(made, new TransformDirtyComponent());
        AddComponent(made, new ArmorPieceComponent { Name = "Clothing", Bone = "chest" });
        AddComponent(made, new ClothingComponent());
        _pieces.Wear(_view.Preview, made);
        return made;
    }

    private void ListGarments()
    {
        _garments.Clear();
        _garments.AddRange(Proto.EntityPrototypeIds.Where(id => ClothingDraft.Is(id, Proto)).Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The entities that have a model and no skeleton to speak of, and then the model files.</summary>
    private void ListSources()
    {
        _hardSources.Clear();
        _hardSources.AddRange(_view.MeshPrototypeIds().Where(id => IsModel(_view.PrototypeComponentField(id, "LoadMesh", "meshPath"))));
        if (Directory.Exists(Path.Combine("Assets", "Models")))
            _hardSources.AddRange(Directory.EnumerateFiles(Path.Combine("Assets", "Models"), "*.*", SearchOption.AllDirectories).Where(IsModel)
                .Select(f => f.Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase));
        _source = Math.Max(0, _hardSources.IndexOf("SteelHelmet"));
    }

    private static bool IsModel(string? path) => path != null && ModelFiles.Contains(Path.GetExtension(path).ToLowerInvariant());

    public void Load(string id)
    {
        if (ClothingDraft.Load(id, Proto) is not { } draft) { SetStatus($"{id} is no clothing."); return; }
        Open(id, draft);
        SetStatus(draft.Parent.Length > 0 ? $"{id} is a variant of {draft.Parent}." : $"{id} has {draft.Clothing.Soft.Count} soft and {draft.Clothing.Hard.Count} hard parts.");
    }

    private void Open(string id, ClothingDraft draft)
    {
        (_id, Draft, _placing, _row) = (id, draft, false, 0);
        // What it starts as is where undo ends.
        Edits.Reset();
        SetText("NameInput", id);
        var first = AllParts().FirstOrDefault();
        Select(first.Name ?? string.Empty, first.Hard);
        Touch();
    }

    /// <summary>Something new, with one soft part.</summary>
    public void Start(SoftKind kind) => Start(kind.ToString());

    /// <summary>Something new, from one of the <see cref="ClothFitPrototype.Starts"/>.</summary>
    public void Start(string name)
    {
        var draft = new ClothingDraft();
        var part = New(name);
        string socket = part.Kind switch
        {
            SoftKind.Pants => "Legs",
            SoftKind.Belt => "Belt",
            SoftKind.Coif => "Hood",
            SoftKind.Helmet or SoftKind.Crest => "Head",
            SoftKind.Collar => "Neck",
            SoftKind.Cape => "Back",
            SoftKind.Shoe => "Feet",
            SoftKind.Sock => "Socks",
            SoftKind.Mask => "Face",
            SoftKind.Bandolier => "Vest",
            _ => "Shirt"
        };
        draft.Piece = new ArmorPieceComponent { Name = $"New {name.ToLowerInvariant()}", Socket = socket, Bone = BoneOf(socket) };
        draft.Clothing.Soft[name] = part;
        Open(string.Empty, draft);
        SetStatus("Shape it with the numbers on the right, and give it a name to save it.");
    }

    private ClothFitPrototype? Fit => Body?.Fit ?? Proto.TryIndex<ClothFitPrototype>(ClothFitPrototype.DefaultId);

    private SoftPart New(string name) =>
        Fit?.Starts.GetValueOrDefault(name) is { } start ? StateCopy.Of(start) : new SoftPart { Kind = Enum.TryParse<SoftKind>(name, out var kind) ? kind : SoftKind.Shirt };

    /// <summary>What a part can be started from.</summary>
    private string[] StartNames() => Fit is { Starts.Count: > 0 } fit ? [.. fit.Starts.Keys] : Enum.GetNames<SoftKind>();

    private void MakeVariant()
    {
        if (_id.Length == 0) { SetStatus("Save this one first. A variant needs something to be a variant of."); return; }
        string of = _id;
        Open(string.Empty, Draft.Variant(of));
        SetStatus($"A variant of {of}. Change what should be different and save it under a new name. The rest follows {of}.");
    }

    public void WearWith(string id)
    {
        if (SkeletonHierarchy.IsAlive(_with))
        {
            _pieces.Unequip(_with);
            DespawnEntity(_with);
        }
        (_with, _withId) = (Entity.Null, string.Empty);
        if (ClothingDraft.Load(id, Proto) is not { } other) return;
        _with = Spawn();
        _with.Get<ClothingComponent>() = other.Clothing;
        _withId = id;
    }

    // =====================================================================================================
    // Editing
    // =====================================================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("cloth:", StringComparison.Ordinal)) _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("cloth:", StringComparison.Ordinal)) _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    [Event]
    public void OnLeaving(ref UiScreenLeavingEvent ev)
    {
        if (ev.Cancelled || ev.From != ScreenId || !_leaveGuard.Holds(Edits.Changed)) return;
        ev.Cancelled = true;
        SetStatus(UnsavedGuard.Message);
    }

    /// <summary>Does what a button does (tests go the same way).</summary>
    public void Handle(string action, Entity widget = default, string text = "")
    {
        _uiStale = true;
        if (_drops.TryHandle(action, widget, text)) return;
        if (_table.TryHandle(action, widget, text, _rows, out int row, out bool changed))
        {
            _row = row;
            if (changed) Touch();
            return;
        }
        switch (action)
        {
            case "cloth:new": _leaveGuard.Switch(Edits.Changed, _kind, SetStatus, Start); break;
            case "cloth:variant": MakeVariant(); break;
            case "cloth:add-soft": AddSoft(_kind); break;
            case "cloth:add-hard": AddHard(_hardSources.ElementAtOrDefault(_source) ?? string.Empty); break;
            case "cloth:remove": Remove(); break;
            case "cloth:copy": Copy(); break;
            case "cloth:as-parent": TakeFromParent(); break;
            case "cloth:rename": Rename(text.Trim()); break;
            case "cloth:place": Place(); break;
            case "cloth:space": Gizmo.Local = !Gizmo.Local; break;
            case "cloth:revert" when _id.Length > 0: Load(_id); break;
            case "cloth:save": Save((text.Length > 0 ? text : GetText("NameInput")).Trim()); break;
            case "cloth:save-hard": SaveHard((text.Length > 0 ? text : GetText("HardInput")).Trim()); break;
            case var _ when action.StartsWith("cloth:color ", StringComparison.Ordinal): Paint(action["cloth:color ".Length..]); break;
        }
    }

    private List<(string Name, bool Hard)> AllParts() => [.. Draft.Clothing.Soft.Keys.Select(k => (k, false)), .. Draft.Clothing.Hard.Keys.Select(k => (k, true))];

    private List<string> PartNames() => [WholeGarment, .. AllParts().Select(p => p.Hard ? $"{p.Name}  (hard)" : $"{p.Name}  ({Draft.Clothing.Soft[p.Name].Kind})")];

    private void Pick(int index)
    {
        var (name, hard) = index < 0 ? (string.Empty, false) : AllParts()[index];
        Select(name, hard);
    }

    /// <summary>Picks a part. Without a name, or one that there is, it is the whole garment.</summary>
    public void Select(string name, bool hard)
    {
        if (!AllParts().Contains((name, hard))) (name, hard) = (string.Empty, false);
        if ((name, hard) != (_part, _hard)) _row = 0;
        (_part, _hard, _placing) = (name, hard, false);
        SetText("PartInput", name);
        _rowsStale = _uiStale = true;
    }

    /// <summary>The draft changed: the figure puts it on.</summary>
    public void Touch()
    {
        _rowsStale = _uiStale = true;
        if (!SkeletonHierarchy.IsAlive(_worn)) return;
        // A copy, so that a change to the draft isn't on the figure before it says so.
        _worn.Get<ClothingComponent>() = StateCopy.Of(Draft.Clothing) with { Revision = ++_revision };
    }

    /// <summary>The rows that are listed for what is picked.</summary>
    public IReadOnlyList<PropertyTable.Row> Rows
    {
        get
        {
            if (_rowsStale) ListRows();
            return _rows;
        }
    }

    private void ListRows()
    {
        _rowsStale = false;
        _rows.Clear();
        object? above = _part.Length == 0 ? null : Draft.Above(_part, _hard, Proto);
        if (Soft is { } soft) _rows.AddRange(_fields.Of(soft, above as SoftPart));
        else if (Hard is { } hard) _rows.AddRange(_fields.Of(hard, above as HardPart, Body?.Bones.BoneNames.Order(StringComparer.OrdinalIgnoreCase).ToList() ?? [], MoveToBone));
        else _rows.AddRange(_fields.OfAll(Draft, Sockets().Select(s => s.Name).ToList(), BoneOf));
        _row = Math.Clamp(_row, 0, Math.Max(0, _rows.Count - 1));
    }

    private List<ArmorSocket> Sockets() =>
        SkeletonHierarchy.IsAlive(_view.Preview) && _view.Preview.Has<ArmorSocketsComponent>() ? _view.Preview.Get<ArmorSocketsComponent>().Sockets ?? [] : [];

    private string BoneOf(string socket) => Sockets().FirstOrDefault(s => s.Name == socket)?.Bone ?? "chest";

    /// <summary>One more soft part, from one of the <see cref="ClothFitPrototype.Starts"/>.</summary>
    public void AddSoft(string start)
    {
        string name = Draft.FreeName(start);
        Draft.Clothing.Soft[name] = New(start);
        Select(name, false);
        Touch();
        SetStatus($"Added {name}.");
    }

    /// <summary>Puts a model on: an entity by its name, or a file. One that is made for a place on the body goes there.</summary>
    public void AddHard(string source)
    {
        if (source.Length == 0) { SetStatus("There are no models."); return; }
        bool entity = Proto.HasEntityPrototype(source);
        var part = new HardPart { Entity = entity ? source : string.Empty, Mesh = entity ? string.Empty : source };
        HardShape shape;
        var model = HardModel.Of(part, Proto);
        try { shape = new HardShape(_meshes.ReadFile(model.Mesh), model.MeshOffset); }
        catch (Exception ex)
        {
            SetStatus($"{source} can't be read: {ex.Message}");
            return;
        }

        var fit = entity ? HardModel.Component<ArmorPieceComponent>(source, "ArmorPiece", Proto) : null;
        if (fit is { } piece && Sockets().FirstOrDefault(s => s.Name == piece.Socket) is { } socket)
            (part.Bone, part.Offset, part.Rotation, part.Scale) = (socket.Bone, socket.Offset, socket.SafeRotation, socket.SafeScale);
        else
        {
            var size = shape.High - shape.Low;
            float most = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
            part.Scale = new Vector3(most > FirstSize ? FirstSize / most : 1f);
            if (Body is { } body) Stick(part, body, body.Points.Where(p => p.Arm < 0.1f && MathF.Abs(p.At.X) < 0.03f && MathF.Abs(p.At.Y - body.Rest("chest").Translation.Y) < 0.06f).DefaultIfEmpty(body.Points[0]).MaxBy(p => p.At.Z));
        }
        string name = Draft.FreeName(entity ? source : Path.GetFileNameWithoutExtension(source));
        Draft.Clothing.Hard[name] = part;
        Select(name, true);
        Touch();
        SetStatus($"Put the {name} on the {part.Bone}. Drag its arrows, or click Move with mouse and then the body.");
    }

    private void Remove()
    {
        if (_part.Length == 0) { SetStatus("Pick a part to take off."); return; }
        string gone = _part;
        if (_hard) Draft.Clothing.Hard.Remove(gone); else Draft.Clothing.Soft.Remove(gone);
        var next = AllParts().FirstOrDefault();
        Select(next.Name ?? string.Empty, next.Hard);
        Touch();
        SetStatus($"Took {gone} off.");
    }

    private void Copy()
    {
        if (_part.Length == 0) return;
        string name = Draft.FreeName(_part);
        if (Hard is { } hard) Draft.Clothing.Hard[name] = StateCopy.Of(hard);
        else if (Soft is { } soft) Draft.Clothing.Soft[name] = StateCopy.Of(soft);
        Select(name, _hard);
        Touch();
    }

    private void TakeFromParent()
    {
        switch (_part.Length == 0 ? null : Draft.Above(_part, _hard, Proto))
        {
            case SoftPart soft: Draft.Clothing.Soft[_part] = soft; break;
            case HardPart hard: Draft.Clothing.Hard[_part] = hard; break;
            default: SetStatus(Draft.Parent.Length == 0 ? "This one is no variant." : "The parent has no such part."); return;
        }
        Touch();
        SetStatus($"{_part} is as in {Draft.Parent} again.");
    }

    /// <summary>A part by another name is another part, so one from the parent keeps its name.</summary>
    private void Rename(string name)
    {
        if (_part.Length == 0 || name.Length == 0 || name == _part) return;
        if (Draft.Above(_part, _hard, Proto) != null) { SetStatus("The parent calls it that, so it keeps its name."); SetText("PartInput", _part); return; }
        if (Draft.FreeName(name) != name) { SetStatus($"There already is a {name}."); return; }
        if (Hard is { } hard) { Draft.Clothing.Hard.Remove(_part); Draft.Clothing.Hard[name] = hard; }
        else if (Soft is { } soft) { Draft.Clothing.Soft.Remove(_part); Draft.Clothing.Soft[name] = soft; }
        Select(name, _hard);
        Touch();
    }

    private void Paint(string color)
    {
        if (!ClothingRows.TryColor(color, out var to)) return;
        if (Soft is { } soft) (soft.Color, soft.Accent) = (to, to * 0.75f);
        else if (Hard is { } hard) (hard.Color, hard.Accent, hard.Painted) = (to, to * 0.75f, hard.Entity.Length > 0);
        else { SetStatus("Pick a part to color."); return; }
        Touch();
    }

    /// <summary>Hangs the part on another bone. It stays where it is.</summary>
    public void MoveToBone(string bone)
    {
        if (Hard is not { } hard || Body is not { } body || !body.Has(bone)) return;
        var (at, turn) = HardPose.Of(hard).Resting(body);
        Set(hard, HardPose.From(body, bone, at, turn));
        Touch();
    }

    private static void Set(HardPart part, HardPose pose) => (part.Bone, part.Offset, part.Rotation) = (pose.Bone, pose.Offset, pose.Rotation);

    // =====================================================================================================
    // Saving
    // =====================================================================================================

    public bool Save(string id)
    {
        if (!PrototypeFileWriter.IsValidId(id)) { SetStatus("A name can have letters, digits, '_', '-' and '.'."); return false; }
        bool same = string.Equals(id, _id, StringComparison.OrdinalIgnoreCase);
        if (same) id = _id;
        if (!same && Proto.HasEntityPrototype(id)) { SetStatus($"There already is a {id}. Load it to change it."); return false; }
        if (AllParts().Count == 0) { SetStatus("Not saved: it has no parts."); return false; }
        try
        {
            string path = Draft.Save(id, Proto);
            _id = id;
            ListGarments();
            Edits.Saved();
            SetText("NameInput", id);
            _rowsStale = true;
            SetStatus($"Saved {id} in {Path.GetFileName(path)}{(Draft.Parent.Length > 0 ? $", with only what is different from {Draft.Parent}" : "")}.");
            return true;
        }
        catch (Exception ex)
        {
            LogError($"Saving clothing '{id}' failed: {ex.Message}");
            SetStatus($"Not saved: {ex.Message}");
            return false;
        }
    }

    /// <summary>Makes an entity of the model of a part, which then uses it.</summary>
    public bool SaveHard(string id)
    {
        if (Hard is not { Mesh.Length: > 0, Entity.Length: 0 } hard) { SetStatus("Pick a hard part that is still a model file."); return false; }
        if (!PrototypeFileWriter.IsValidId(id)) { SetStatus("A name can have letters, digits, '_', '-' and '.'."); return false; }
        if (Proto.HasEntityPrototype(id)) { SetStatus($"There already is a {id}."); return false; }
        try
        {
            string path = HardPartAuthoring.Save(id, hard, out string text);
            Proto.RegisterEntityText(text);
            (hard.Entity, hard.Mesh) = (id, string.Empty);
            string source = _hardSources.ElementAtOrDefault(_source) ?? string.Empty;
            ListSources();
            _source = Math.Max(0, _hardSources.IndexOf(source));
            Touch();
            SetStatus($"{id} is an entity now, in {Path.GetFileName(path)}.");
            return true;
        }
        catch (Exception ex)
        {
            LogError($"Saving hard part '{id}' failed: {ex.Message}");
            SetStatus($"Not saved: {ex.Message}");
            return false;
        }
    }

    // =====================================================================================================
    // The view
    // =====================================================================================================

    private void Place()
    {
        if (Hard == null) { SetStatus("Pick a hard part. Soft parts are shaped by their numbers."); return; }
        _placing = !_placing;
        SetStatus(_placing ? "Click the body where it should go. Right-click to stop." : string.Empty);
    }

    /// <summary>Puts the picked hard part on the body where a line meets it, with its back to the skin.</summary>
    public bool PlaceAt(Vector3D<double> from, Vector3 direction)
    {
        if (Hard is not { } hard || Body is not { } body || !_bodies.TrySkin(_view.Preview, out var skin, out _)) return false;
        if (_skinOf != body) (_skinOf, _skin) = (body, new HardShape(body.Triangles.SelectMany(t => new[] { body.Points[t.A].At, body.Points[t.B].At, body.Points[t.C].At })));
        if (!Matrix4X4.Invert(SkeletonHierarchy.ComputeWorldMatrix(skin), out var back)) return false;
        var start = Vector3D.Transform(from, back).ToFloat();
        var along = Vector3D.Transform(from + direction.ToDouble(), back).ToFloat() - start;
        if (!_skin!.Hit(start, along, out float distance, out _)) return false;
        var at = start + along * distance;
        Stick(hard, body, body.Points.MinBy(p => Vector3.DistanceSquared(p.At, at)) with { At = at });
        _placing = false;
        Touch();
        SetStatus($"It is on the {hard.Bone}.");
        return true;
    }

    /// <summary>On the skin, with its Z pointing away from the body, on the bone that moves the skin most.</summary>
    private static void Stick(HardPart part, ClothBody body, in SkinPoint skin)
    {
        var out_ = skin.Out;
        var right = Vector3.Cross(MathF.Abs(out_.Y) > 0.95f ? Vector3.UnitZ : Vector3.UnitY, out_);
        right = Vector3.Normalize(right);
        var up = Vector3.Cross(out_, right);
        var turn = Quaternion.CreateFromRotationMatrix(new Matrix4x4(right.X, right.Y, right.Z, 0f, up.X, up.Y, up.Z, 0f, out_.X, out_.Y, out_.Z, 0f, 0f, 0f, 0f, 1f));
        string bone = body.Bones.BoneNames[(int)skin.Pull.Bones.X];
        Set(part, HardPose.From(body, bone, skin.At + out_ * 0.02f, turn));
    }

    private bool TryHardPlace(HardPart part, out Matrix4X4<double> bone, out Vector3D<double> at, out Quaternion turn, out float size)
    {
        (bone, at, turn, size) = (default, default, Quaternion.Identity, 1f);
        if (!SkeletonHierarchy.IsAlive(_view.Preview) || !SkeletonHierarchy.BoneMap(_view.Preview).TryGetValue(part.Bone, out var on) || !SkeletonHierarchy.IsAlive(on)) return false;
        bone = SkeletonHierarchy.ComputeWorldMatrix(on);
        (at, turn, size) = HardPose.Of(part).In(bone, Body);
        return true;
    }

    private Vector3D<double> Eye => _view.Camera.IsAlive() ? _view.Camera.Get<TransformComponent>().Position : _view.Focus;

    private void UseMouse()
    {
        bool overUi = Input.IsMouseCapturedByUi;
        if (_placing)
        {
            if (Input.IsMouseButtonPressed(MouseButton.Right)) Place();
            else if (!overUi && Input.IsMouseButtonPressed(MouseButton.Left) && EditorViewport.TryMouseRay(out var from, out var way) && !PlaceAt(from, way)) SetStatus("There is no body there.");
            return;
        }
        if (Hard is not { } hard || !TryHardPlace(hard, out _, out var at, out var turn, out float size)) return;
        var scale = hard.Scale * size;
        if (Gizmo.Update(ref at, ref turn, ref scale, Eye, !overUi)) MoveTo(at, turn, scale / size);
    }

    /// <summary>Moves, turns and sizes the picked hard part, as the gizmo does.</summary>
    public void MoveTo(Vector3D<double> at, Quaternion turn, Vector3 scale)
    {
        if (Hard is not { } hard || !TryHardPlace(hard, out var bone, out _, out _, out float size)) return;
        var back = Quaternion.Conjugate(BoneColliderMath.ExtractRotation(bone));
        hard.Offset = Vector3.Transform((at - bone.GetTranslation()).ToFloat(), back) / size;
        hard.Rotation = Quaternion.Normalize(back * turn);
        hard.Scale = scale;
        Touch();
    }

    private void Draw()
    {
        if (!_overlay.IsAlive()) return;
        _view.BeginDots(_overlay);
        if (!_placing && Hard is { } hard && TryHardPlace(hard, out _, out var at, out var turn, out _))
        {
            _view.Dot(_overlay, at, HardColor, 6f);
            Gizmo.Draw(_view.Pen, at, turn, Eye);
        }
        _view.EndDots();
    }

    // =====================================================================================================
    // The panels
    // =====================================================================================================

    private void RefreshUi()
    {
        _uiStale = false;
        SetText("StatusLabel", _status);
        SetText("GarmentLabel", (_id.Length > 0 ? _id : "(not saved yet)") + (Edits.Changed ? " *" : ""));
        SetText("PartLabel", _part.Length == 0 ? WholeGarment : PartNames()[1 + AllParts().IndexOf((_part, _hard))]);
        SetText("KindLabel", _kind);
        SetText("SourceLabel", _hardSources.ElementAtOrDefault(_source) is { } source ? Path.GetFileName(source) : "-");
        SetText("WithLabel", _withId.Length > 0 ? _withId : NothingWith);
        SetText("PlaceButton", _placing ? "Stop" : "Move with mouse");
        SetText("SpaceButton", Gizmo.Local ? "Axes: part" : "Axes: world");
    }

    public void SetStatus(string text)
    {
        _status = text;
        _uiStale = true;
        if (text.Length > 0) LogInfo(text);
    }

    private string GetText(string name) =>
        _widgets.TryGetValue(name, out var widget) && widget.IsAlive() && widget.Has<WidgetTextComponent>() ? widget.Get<WidgetTextComponent>().Text ?? string.Empty : string.Empty;

    private void SetText(string name, string text)
    {
        if (_widgets.TryGetValue(name, out var widget) && widget.IsAlive() && widget.Has<WidgetTextComponent>()) widget.Get<WidgetTextComponent>().Text = text;
    }
}
