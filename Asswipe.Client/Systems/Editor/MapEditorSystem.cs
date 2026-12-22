using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.Networking;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Movement;
using Silk.NET.Input;
using Silk.NET.Maths;
using Asswipe.Client.Graphics.Overlay;

namespace Asswipe.Client.Systems.Editor;

/// <summary>What the Map Editor treats a map entity as, from its components.</summary>
public enum MapObjectKind : byte { Brush = 0, Lane, Zone, Spawn, Prop }

/// <summary>
/// Drives the "MapEditor" screen (Editor Selector > Map Editor): builds and edits a <see cref="MapDocument"/> live in the
/// world through <see cref="MapSystem"/> (without spawning characters), and saves it to <c>Assets/Maps/&lt;id&gt;.yml</c>.
///
/// <list type="bullet">
/// <item><b>Files</b>: cycle the maps in the folder, load, new, save (Ctrl+S), and Play to test the saved map in
/// Single Player.</item>
/// <item><b>Placement</b>: add boxes (floor, wall, platform, ramp, cover), lanes, free-roam zones, player and enemy spawns
/// and props in front of the camera, snapped to the grid. Click an object in the viewport to select it (boxes by ray,
/// markers by distance on screen), drag it with the left mouse on its own height plane, nudge it with the arrow keys
/// (camera-relative, PageUp/PageDown for height), turn it with [ and ], duplicate (Ctrl+D) or delete it (Delete).</item>
/// <item><b>Properties</b>: every field of the selected object (position, rotation or yaw, size, colour, tag, lane count and
/// width, zone extents, spawn kind, team and prototype...) through one stepper; Shift steps coarse.</item>
/// <item><b>Overlay</b>: lanes, zones, spawns (with facing) and props are drawn as dot wires over the 3D view; boxes render
/// as themselves, and the selection is outlined.</item>
/// </list>
///
/// Camera: RMB orbit, MMB pan, wheel zoom, F frames the selection.
/// </summary>
public sealed class MapEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private SinglePlayerSystem _singlePlayer = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public const string ScreenId = "MapEditor";
    public const string NewMapId = "NewMap";

    private static readonly Vector4 LaneColor = new(1.0f, 0.78f, 0.25f, 0.9f);
    private static readonly Vector4 ZoneColor = new(0.3f, 0.9f, 0.5f, 0.85f);
    private static readonly Vector4 BlockEndColor = new(1f, 0.35f, 0.3f, 0.95f);
    private static readonly Vector4 ArenaEndColor = new(0.4f, 1f, 0.45f, 0.95f);
    private static readonly Vector4 PlayerSpawnColor = new(0.35f, 0.75f, 1.0f, 1f);
    private static readonly Vector4 EnemySpawnColor = new(1.0f, 0.3f, 0.25f, 1f);
    private static readonly Vector4 ItemSpawnColor = new(0.9f, 0.9f, 0.3f, 1f);
    private static readonly Vector4 PropColor = new(0.85f, 0.55f, 1.0f, 1f);
    private static readonly Vector4 SelectColor = new(1f, 1f, 1f, 1f);
    private static readonly Vector4 GridColor = new(1f, 1f, 1f, 0.16f);

    private static readonly (string Name, Vector4 Color)[] Palette =
    {
        ("Concrete", new(0.42f, 0.43f, 0.46f, 1f)), ("Stone", new(0.55f, 0.50f, 0.45f, 1f)), ("Steel", new(0.30f, 0.45f, 0.60f, 1f)),
        ("Wood", new(0.55f, 0.38f, 0.22f, 1f)), ("Rust", new(0.50f, 0.30f, 0.30f, 1f)), ("Dirt", new(0.36f, 0.33f, 0.30f, 1f)),
        ("Moss", new(0.30f, 0.45f, 0.28f, 1f)), ("White", new(0.85f, 0.85f, 0.85f, 1f)), ("Hazard", new(0.85f, 0.65f, 0.10f, 1f)),
    };

    private static readonly HashSet<string> MapOnlyComponents = new(StringComparer.OrdinalIgnoreCase) { "MapInfo", "MapBrush", "LaneTrack", "FreeRoamZone", "SpawnPoint" };

    private static readonly float[] Grids = { 0.25f, 0.5f, 1f, 2f };

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    /// <summary>A row of the property table: the arrows step it (x10 with the coarse step), typing sets it.</summary>
    private PropertyTable.Row Prop(string name, Func<string> show, Action<int> step, Action<float>? number = null, Func<string, bool>? text = null) =>
        new(name, show, s => step(s * (_coarse ? 10 : 1)), number, text);
    private PropertyTable? _table;
    private Entity _propTable = Entity.Null;

    private EditorViewport _view = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null;
    private Entity _status, _mapLabel, _idInput, _nameInput, _selLabel, _propLabel, _valueLabel, _gridLabel, _countLabel, _stepButton;
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    private MapDocument _doc = new();
    private string _mapId = NewMapId;
    private List<MapFiles.Entry> _files = new();
    private int _fileIndex;
    private MapObjectKind? _selKind;
    private int _selUid;
    private readonly List<PropertyTable.Row> _props = new();
    private int _propIndex;
    private int _gridIndex = 2;
    private bool _coarse;
    private bool _worldDirty = true;
    private bool _uiDirty = true;
    private bool _unsaved;
    private string _statusText = string.Empty;
    private bool _dragging;
    private bool _handedOff;
    private Vector3 _dragOffset;
    private float _dragPlane;
    private readonly List<string> _characterProtos = new();
    private readonly List<string> _allProtos = new();

    public MapDocument Document => _doc;
    public string MapId => _mapId;
    public MapObjectKind? SelectedKind => _selKind;
    public int SelectedUid => _selUid;
    public bool Unsaved => _unsaved;
    public string StatusText => _statusText;
    public float Grid => Grids[_gridIndex];
    public EditorViewport View => _view;

    /// <summary>The viewport overlay pen (line/point stats for tests).</summary>
    public OverlayPen OverlayPen => _view.Pen;

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, Vector3D<double>.Zero, "EditorOverlayDot") { MaxDistance = 160f };
    }

    public override void Update(float deltaTime)
    {
        if (_screens.CurrentScreen != ScreenId || !_screens.CurrentRoot.IsAlive())
        {
            if (_root != Entity.Null) Detach();
            _pending.Clear();
            _handedOff = false;
            return;
        }

        // Play handed the world to Single Player; the screen closes on the next frame.
        if (_handedOff) { _pending.Clear(); return; }

        if (_root != _screens.CurrentRoot) Attach(_screens.CurrentRoot);

        while (_pending.Count > 0 && !_handedOff)
        {
            var (action, widget, text) = _pending.Dequeue();
            Handle(action, widget, text);
        }
        if (_handedOff) return;

        _view.UpdateCamera(blockMouse: Gizmo.Dragging);
        HandleViewportInput();
        if (_worldDirty) Rebuild();
        DrawOverlay();
        if (_uiDirty) RefreshUi();
        _table?.Sync(_propTable, _props, _propIndex, _interaction.FocusedWidget);
    }

    // =====================================================================================================
    // Attach / files
    // =====================================================================================================

    private void Attach(Entity root)
    {
        _root = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _status = Proto.FindWidget(root, "StatusLabel");
        _mapLabel = Proto.FindWidget(root, "MapLabel");
        _idInput = Proto.FindWidget(root, "MapIdInput");
        _nameInput = Proto.FindWidget(root, "MapNameInput");
        _selLabel = Proto.FindWidget(root, "SelectionLabel");
        _propLabel = Proto.FindWidget(root, "PropLabel");
        _valueLabel = Proto.FindWidget(root, "ValueLabel");
        _gridLabel = Proto.FindWidget(root, "GridLabel");
        _countLabel = Proto.FindWidget(root, "CountLabel");
        _stepButton = Proto.FindWidget(root, "StepButton");
        _propTable = Proto.FindWidget(root, "PropTable");
        (_table ??= new PropertyTable(Proto, "map", visibleRows: 18)).Detach();

        _characterProtos.Clear();
        _allProtos.Clear();
        foreach (var id in Proto.EntityPrototypeIds.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
        {
            var p = Proto.TryGetEntityPrototype(id);
            // Boxes, lanes, spawn points and the like are placed with their own buttons, not picked as props.
            if (p == null || !p.Components.Keys.Any(MapOnlyComponents.Contains)) _allProtos.Add(id);
            if (p != null && p.Components.Keys.Any(k => string.Equals(k, "CombatMovement", StringComparison.OrdinalIgnoreCase)))
                _characterProtos.Add(id);
        }

        // The editor owns the world while open: no single-player session, no standalone background map.
        _singlePlayer.Leave();
        var local = new List<Entity>();
        var q = new QueryDescription().WithAll<LocalMapEntityComponent>();
        Core.World.Query(in q, (Entity e) => local.Add(e));
        foreach (var e in local) if (e.IsAlive()) DespawnEntity(e);

        _view.EnsureCamera();
        _view.Distance = 28f;
        _view.Pitch = 0.65f;
        _view.Yaw = 0.35f;
        _view.FocusOffset = Vector3.Zero;

        RefreshFiles();
        if (_doc.Entities.Count == 0 && _mapId == NewMapId)
        {
            int arena = _files.FindIndex(f => f.Id == "Arena" && f.Valid);
            if (arena >= 0) LoadFile(_files[arena].Id);
            else NewMap();
        }
        _worldDirty = true;
        _uiDirty = true;
    }

    private void Detach()
    {
        if (_root == Entity.Null) return;
        if (_singlePlayer.ActiveMap.Length == 0) _maps.Unload();
        _view.Close();
        _root = _overlay = _status = _mapLabel = _idInput = _nameInput = _selLabel = _propLabel = _valueLabel = _gridLabel = _countLabel = _stepButton = Entity.Null;
        _dragging = false;
    }

    private void RefreshFiles()
    {
        _files = MapFiles.List();
        _fileIndex = Math.Max(0, _files.FindIndex(f => f.Id == _mapId));
    }

    public bool LoadFile(string id)
    {
        string? path = MapFiles.Resolve(id);
        if (path == null) { SetStatus($"No map '{id}'."); return false; }
        if (!MapSerializer.TryLoad(path, out var doc, out string error)) { SetStatus(error); return false; }
        _doc = doc;
        _mapId = Path.GetFileNameWithoutExtension(path);
        Select(0);
        _unsaved = false;
        _worldDirty = _uiDirty = true;
        SetText(_idInput, _mapId);
        SetText(_nameInput, _doc.Name);
        SetStatus($"Loaded {Path.GetFileName(path)} ({Objects().Count()} objects).");
        return true;
    }

    public void NewMap()
    {
        _doc = new MapDocument();
        SetMapName("New Map");
        var floor = AddEntity("MapBrush", new Vector3(0, -0.25f, 0), "floor");
        Proto.Edit(floor, (ref MapBrushComponent b) => { b.Size = new Vector3(30, 0.5f, 14); b.Color = Palette[0].Color; });
        Proto.Edit(AddEntity("MapLane", Vector3.Zero, "main"), (ref LaneTrackComponent l) => l.HalfLength = 13f);
        Proto.SetEuler(AddEntity("PlayerSpawn", new Vector3(-8, 0, 0), "p1"), new Vector3(0, 90, 0));
        Proto.SetEuler(AddEntity("LightSun", new Vector3(0, 20, 0), "sun"), new Vector3(-50, 30, 0));
        AddEntity("Light", new Vector3(0, 4, 3), "lamp");
        _mapId = UniqueFileId(NewMapId);
        Select(floor.Uid);
        _unsaved = true;
        _worldDirty = _uiDirty = true;
        SetText(_idInput, _mapId);
        SetText(_nameInput, _doc.Name);
        SetStatus("New map: a floor, a lane, a player spawn and lights. Save to write it.");
    }

    private MapEntity AddEntity(string proto, Vector3 position, string name)
    {
        var e = _doc.Add(proto);
        SetPosition(e, position);
        if (name.Length > 0) SetName(e, name);
        return e;
    }

    private void SetMapName(string name)
    {
        var settings = _doc.Settings ?? _doc.Add(MapDocument.SettingsPrototype);
        Proto.Edit(settings, (ref MapInfoComponent m) => m.Name = name);
    }

    private void SetName(MapEntity e, string name)
    {
        if (name.Length > 0) e.SetOverride("MapName", "name", name);
        else e.RemoveOverride("MapName", "name", dropEmpty: true);
    }

    private static string NameOf(MapEntity e) => e.GetOverride("MapName", "name") as string ?? string.Empty;

    private string UniqueFileId(string baseId)
    {
        string id = baseId;
        for (int i = 2; MapFiles.Resolve(id) != null; i++) id = baseId + i;
        return id;
    }

    public bool Save(string? id = null)
    {
        id = string.IsNullOrWhiteSpace(id) ? (GetText(_idInput).Trim() is { Length: > 0 } typed ? typed : _mapId) : id.Trim();
        if (!Asswipe.Shared.YAML.PrototypeFileWriter.IsValidId(id)) { SetStatus($"'{id}' is not a valid file id (letters, digits, _ - .)."); return false; }
        string name = GetText(_nameInput).Trim();
        if (name.Length > 0 && name != _doc.Name) SetMapName(name);
        if (string.IsNullOrWhiteSpace(_doc.Name)) SetMapName(id);
        try
        {
            string path = MapFiles.Save(id, _doc);
            _mapId = id;
            _unsaved = false;
            RefreshFiles();
            SetStatus($"Saved {path}");
            _uiDirty = true;
            return true;
        }
        catch (Exception ex)
        {
            SetStatus($"Save failed: {ex.GetBaseException().Message}");
            return false;
        }
    }

    // =====================================================================================================
    // Actions
    // =====================================================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("map:", StringComparison.Ordinal)) _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("map:", StringComparison.Ordinal)) _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    /// <summary>Runs an editor action by name (buttons, keys and tests share this path).</summary>
    public void Handle(string action, Entity widget = default, string text = "")
    {
        _uiDirty = true;
        if (_table != null && _table.Owns(action))
        {
            // The property table: every property of the selection listed, stepped with its arrows or typed into.
            if (_table.TryHandle(action, widget, text, _props, out int row, out bool changed))
            {
                _propIndex = row;
                if (changed) { Edited(); BuildProps(); }
            }
            return;
        }
        int dir = action.EndsWith("next") || action.EndsWith("inc") ? 1 : -1;
        switch (action)
        {
            case "map:file-prev":
            case "map:file-next":
                RefreshFiles();
                if (_files.Count > 0) _fileIndex = (_fileIndex + dir + _files.Count) % _files.Count;
                break;
            case "map:load":
                if (_files.Count > 0 && _fileIndex < _files.Count) LoadFile(_files[_fileIndex].Id);
                break;
            case "map:new": NewMap(); break;
            case "map:save":
            case "map:id": Save(action == "map:id" ? text : null); break;
            case "map:name":
                SetMapName(text.Trim());
                _unsaved = true;
                break;
            case "map:play":
                if (!Save()) break;
                // Hand the world over: close the editor's camera first so Single Player's camera switch sees the game cameras.
                Detach();
                _handedOff = true;
                if (!_singlePlayer.Play(_mapId)) { _handedOff = false; SetStatus(_singlePlayer.LastError); _worldDirty = true; }
                break;

            case "map:add-floor": AddBrush(BrushTag.Floor, new Vector3(8, 0.5f, 8), Palette[0].Color, 0f); break;
            case "map:add-wall": AddBrush(BrushTag.Wall, new Vector3(8, 4, 0.5f), Palette[1].Color, 2f); break;
            case "map:add-platform": AddBrush(BrushTag.Platform, new Vector3(4, 0.3f, 2.2f), Palette[2].Color, 1.25f); break;
            case "map:add-ramp": AddBrush(BrushTag.Ramp, new Vector3(4, 0.3f, 2.2f), Palette[2].Color, 0.6f, new Vector3(0, 0, 17)); break;
            case "map:add-cover": AddBrush(BrushTag.Cover, new Vector3(1, 1, 1), Palette[3].Color, 0.5f); break;
            case "map:add-lane":
            {
                var lane = AddEntity("MapLane", Snap(PlacementPoint() with { Y = 0 }), UniqueName("lane"));
                Proto.Edit(lane, (ref LaneTrackComponent l) => l.HalfLength = 12f);
                Added(lane);
                break;
            }
            case "map:add-zone": Added(AddEntity("MapZone", Snap(PlacementPoint() with { Y = 2 }), UniqueName("zone"))); break;
            case "map:add-player": Added(AddEntity("PlayerSpawn", Snap(PlacementPoint()), UniqueName("player"))); break;
            case "map:add-enemy":
            {
                var spawn = AddEntity("EnemySpawn", Snap(PlacementPoint()), UniqueName("enemy"));
                string foe = _characterProtos.FirstOrDefault(p => p == "ArmoredFoe") ?? _characterProtos.FirstOrDefault() ?? string.Empty;
                Proto.Edit(spawn, (ref SpawnPointComponent s) => s.Prototype = foe);
                Added(spawn);
                break;
            }
            case "map:add-prop":
                Added(AddEntity(_allProtos.Contains("Light") ? "Light" : _allProtos.FirstOrDefault() ?? string.Empty, Snap(PlacementPoint() with { Y = 3 }), UniqueName("prop")));
                break;

            case "map:sel-prev":
            case "map:sel-next":
                CycleSelection(dir);
                break;
            case "map:duplicate": Duplicate(); break;
            case "map:delete": Delete(); break;
            case "map:focus": FocusSelection(); break;

            case "map:prop-prev":
            case "map:prop-next":
                if (_props.Count > 0) _propIndex = (_propIndex + dir + _props.Count) % _props.Count;
                break;
            case "map:val-dec":
            case "map:val-inc":
                if (_propIndex < _props.Count) { _props[_propIndex].Step(dir); Edited(); }
                break;
            case "map:step": _coarse = !_coarse; break;
            case "map:grid": _gridIndex = (_gridIndex + 1) % Grids.Length; break;
        }
    }

    private static LaneEndMode NextEnd(LaneEndMode m, float step) => (LaneEndMode)(((int)m + (step >= 0 ? 1 : 2)) % 3);

    /// <summary>A lane end with Auto resolved against the document's zones (what the game will do there).</summary>
    private LaneEndMode ResolvedEnd(MapEntity lane, int side)
    {
        var zones = Objects().Where(o => KindOf(o) == MapObjectKind.Zone)
            .Select(z => (PositionOf(z), MapMath.Euler(Proto.GetEuler(z)), Proto.Get<FreeRoamZoneComponent>(z).HalfExtents)).ToList();
        return LaneMath.ResolveEnd(Proto.Get<LaneTrackComponent>(lane), PositionOf(lane), MapMath.Euler(Proto.GetEuler(lane)), side, zones);
    }

    private string EndLabel(MapEntity lane, int side)
    {
        var m = Proto.Get<LaneTrackComponent>(lane).End(side);
        return m == LaneEndMode.Auto ? $"Auto ({ResolvedEnd(lane, side)})" : m.ToString();
    }

    private string UniqueName(string prefix)
    {
        var set = new HashSet<string>(_doc.Entities.Select(NameOf), StringComparer.OrdinalIgnoreCase);
        for (int i = 1; ; i++) if (!set.Contains(prefix + i)) return prefix + i;
    }

    private void AddBrush(BrushTag tag, Vector3 size, Vector4 color, float centerY, Vector3 rotation = default)
    {
        var p = Snap(PlacementPoint());
        var e = AddEntity("MapBrush", new Vector3(p.X, p.Y + centerY, p.Z), UniqueName(tag.ToString().ToLowerInvariant()));
        if (rotation != default) Proto.SetEuler(e, rotation);
        Proto.Edit(e, (ref MapBrushComponent b) => { b.Tag = tag; b.Size = size; b.Color = color; });
        Added(e);
    }

    private void Added(MapEntity e)
    {
        Select(e.Uid);
        Edited();
        SetStatus($"Added {Describe(e.Uid)}.");
    }

    private void Edited()
    {
        _unsaved = true;
        _worldDirty = true;
        _uiDirty = true;
    }

    /// <summary>Where new objects go: the ground point under the screen centre (or the orbit focus).</summary>
    private Vector3 PlacementPoint()
    {
        _view.Basis(out Vector3 forward, out _, out _);
        Vector3 eye = SkeletonHierarchy.IsAlive(_view.Camera) ? _view.Camera.Get<TransformComponent>().Position.ToFloat() : Vector3.Zero;
        if (forward.Y < -0.05f)
        {
            float t = -eye.Y / forward.Y;
            if (t > 0f && t < 200f) return eye + forward * t;
        }
        return _view.Focus.ToFloat() with { Y = 0f };
    }

    private Vector3 Snap(Vector3 v)
    {
        float g = Grid;
        return new Vector3(MathF.Round(v.X / g) * g, MathF.Round(v.Y / g) * g, MathF.Round(v.Z / g) * g);
    }

    // =====================================================================================================
    // Selection
    // =====================================================================================================

    /// <summary>What an entity is edited as; null for the map's settings, which have no place in the world.</summary>
    public MapObjectKind? KindOf(MapEntity e)
    {
        if (Proto.Has<MapInfoComponent>(e)) return null;
        if (Proto.Has<MapBrushComponent>(e)) return MapObjectKind.Brush;
        if (Proto.Has<LaneTrackComponent>(e)) return MapObjectKind.Lane;
        if (Proto.Has<FreeRoamZoneComponent>(e)) return MapObjectKind.Zone;
        if (Proto.Has<SpawnPointComponent>(e)) return MapObjectKind.Spawn;
        return MapObjectKind.Prop;
    }

    /// <summary>The selectable entities, by kind then uid (the Tab order).</summary>
    private IEnumerable<MapEntity> Objects() => _doc.Entities.Where(e => KindOf(e) != null).OrderBy(e => KindOf(e)).ThenBy(e => e.Uid);

    private MapEntity? Selected => _selUid == 0 ? null : _doc.Find(_selUid);

    public void Select(int uid)
    {
        var e = uid == 0 ? null : _doc.Find(uid);
        if (e == null || KindOf(e) == null) { e = null; uid = 0; }
        bool changed = uid != _selUid;
        _selUid = uid;
        _selKind = e == null ? null : KindOf(e);
        if (changed) _propIndex = 0;
        BuildProps();
        _uiDirty = true;
    }

    private void CycleSelection(int dir)
    {
        var all = Objects().ToList();
        if (all.Count == 0) { Select(0); return; }
        int at = all.FindIndex(e => e.Uid == _selUid);
        int next = at < 0 ? (dir > 0 ? 0 : all.Count - 1) : (at + dir + all.Count) % all.Count;
        Select(all[next].Uid);
    }

    private void Duplicate()
    {
        if (Selected is not { } source) return;
        var copy = _doc.AddCopy(source);
        SetPosition(copy, PositionOf(source) + new Vector3(Grid * 2f, 0, 0));
        string name = NameOf(source).TrimEnd("0123456789".ToCharArray());
        if (name.Length > 0) SetName(copy, UniqueName(name));
        Added(copy);
    }

    private void Delete()
    {
        if (Selected is not { } e) return;
        string what = Describe(e.Uid);
        var kind = KindOf(e);
        int at = Objects().Where(o => KindOf(o) == kind).ToList().FindIndex(o => o.Uid == e.Uid);
        _doc.Remove(e.Uid);
        var rest = Objects().Where(o => KindOf(o) == kind).ToList();
        Select(rest.Count > 0 ? rest[Math.Min(at, rest.Count - 1)].Uid : 0);
        Edited();
        SetStatus($"Deleted {what}.");
    }

    private void FocusSelection() => _view.FocusOffset = Selected is { } e ? PositionOf(e) : Vector3.Zero;

    private Vector3 PositionOf(MapEntity e) => Proto.Get<TransformComponent>(e).Position.ToFloat();

    private void SetPosition(MapEntity e, Vector3 p) => Proto.Edit(e, (ref TransformComponent t) => t.Position = p.ToDouble());

    public Vector3 PositionOf(int uid) => _doc.Find(uid) is { } e ? PositionOf(e) : Vector3.Zero;

    public void SetPosition(int uid, Vector3 p)
    {
        if (_doc.Find(uid) is not { } e) return;
        SetPosition(e, p);
        Edited();
    }

    private void Rotate(float degrees)
    {
        if (Selected is not { } e) return;
        var r = Proto.GetEuler(e);
        Proto.SetEuler(e, r with { Y = Wrap(r.Y + degrees) });
        Edited();
    }

    private static float Wrap(float deg)
    {
        deg %= 360f;
        if (deg > 180f) deg -= 360f;
        if (deg <= -180f) deg += 360f;
        return deg;
    }

    public string Describe(int uid)
    {
        if (_doc.Find(uid) is not { } e) return "nothing";
        string name = NameOf(e) is { Length: > 0 } n ? $"'{n}'" : $"#{e.Uid}";
        return KindOf(e) switch
        {
            MapObjectKind.Brush => $"{Proto.Get<MapBrushComponent>(e).Tag} {name}",
            MapObjectKind.Lane => $"lane track {name}",
            MapObjectKind.Zone => $"free-roam zone {name}",
            MapObjectKind.Spawn => $"{Proto.Get<SpawnPointComponent>(e).Kind} spawn {name}",
            _ => $"prop {name} ({e.Proto})"
        };
    }

    /// <summary>Picks the object under the mouse: boxes by ray, everything else by on-screen distance to its marker.</summary>
    public bool Pick(Vector3D<double> rayOrigin, Vector3 rayDir, Vector2 mouse, out int uid)
    {
        uid = 0;
        float best = float.MaxValue;
        Vector3 o = rayOrigin.ToFloat();

        // Markers first: they sit on top of the floor boxes and are small, so they win within 16 px.
        float bestPx = 16f;
        foreach (var e in Objects())
        {
            if (KindOf(e) == MapObjectKind.Brush) continue;
            if (!EditorViewport.TryProject(PositionOf(e).ToDouble(), out Vector2 screen)) continue;
            float px = Vector2.Distance(screen, mouse);
            if (px < bestPx) { bestPx = px; uid = e.Uid; }
        }
        if (uid != 0) return true;

        foreach (var e in Objects())
        {
            if (KindOf(e) != MapObjectKind.Brush) continue;
            var size = Proto.Get<MapBrushComponent>(e).Size;
            if (MapMath.RayBox(o, rayDir, PositionOf(e), MapMath.Euler(Proto.GetEuler(e)), size * 0.5f, 1000f, out float d, out _) && d < best)
            {
                best = d;
                uid = e.Uid;
            }
        }
        return uid != 0;
    }

    // =====================================================================================================
    // Viewport input
    // =====================================================================================================

    private void HandleViewportInput()
    {
        bool keys = !Input.IsKeyboardCapturedByUi;
        bool ctrl = Input.IsKeyDownRaw(Key.ControlLeft) || Input.IsKeyDownRaw(Key.ControlRight);
        bool shift = Input.IsKeyDownRaw(Key.ShiftLeft) || Input.IsKeyDownRaw(Key.ShiftRight);

        if (keys)
        {
            if (ctrl && Input.IsKeyPressedRaw(Key.S)) Handle("map:save");
            else if (ctrl && Input.IsKeyPressedRaw(Key.D)) Handle("map:duplicate");
            else if (Input.IsKeyPressedRaw(Key.Delete)) Handle("map:delete");
            else if (Input.IsKeyPressedRaw(Key.F)) Handle("map:focus");
            else if (Input.IsKeyPressedRaw(Key.G)) Handle("map:grid");
            else if (Input.IsKeyPressedRaw(Key.Tab)) Handle(shift ? "map:sel-prev" : "map:sel-next");
            else if (Input.IsKeyPressedRaw(Key.LeftBracket)) Rotate(shift ? -90f : -15f);
            else if (Input.IsKeyPressedRaw(Key.RightBracket)) Rotate(shift ? 90f : 15f);

            if (_selKind != null)
            {
                _view.Basis(out Vector3 forward, out Vector3 right, out _);
                Vector3 flatF = Vector3.Normalize(new Vector3(forward.X, 0, forward.Z) + new Vector3(1e-5f, 0, 0));
                Vector3 flatR = Vector3.Normalize(new Vector3(right.X, 0, right.Z) + new Vector3(1e-5f, 0, 0));
                Vector3 nudge = Vector3.Zero;
                if (Input.IsKeyRepeatingRaw(Key.Up)) nudge += Axis(flatF);
                if (Input.IsKeyRepeatingRaw(Key.Down)) nudge -= Axis(flatF);
                if (Input.IsKeyRepeatingRaw(Key.Right)) nudge += Axis(flatR);
                if (Input.IsKeyRepeatingRaw(Key.Left)) nudge -= Axis(flatR);
                if (Input.IsKeyRepeatingRaw(Key.PageUp)) nudge += Vector3.UnitY;
                if (Input.IsKeyRepeatingRaw(Key.PageDown)) nudge -= Vector3.UnitY;
                if (nudge != Vector3.Zero)
                    SetPosition(_selUid, PositionOf(_selUid) + nudge * Grid * (shift ? 4f : 1f));
            }
        }

        if (Input.IsMouseCapturedByUi && !_dragging && !Gizmo.Dragging) return;

        // The selected brush or prop gets a move / rotate / scale gizmo; its handles win over picking and plane drags.
        if (!_dragging && UpdateGizmo()) return;

        if (Input.IsMouseButtonPressed(MouseButton.Left) && EditorViewport.TryMouseRay(out var origin, out var dir))
        {
            if (Pick(origin, dir, Input.MousePosition, out int uid))
            {
                Select(uid);
                // Drag on the object's own height plane.
                _dragPlane = PositionOf(uid).Y;
                if (RayPlane(origin.ToFloat(), dir, _dragPlane, out Vector3 hit))
                {
                    _dragOffset = PositionOf(uid) - hit;
                    _dragging = true;
                }
                SetStatus($"Selected {Describe(uid)}.");
            }
            else Select(0);
        }

        if (_dragging)
        {
            if (!Input.IsMouseButtonDown(MouseButton.Left) || _selKind == null) { _dragging = false; return; }
            if (EditorViewport.TryMouseRay(out var o2, out var d2) && RayPlane(o2.ToFloat(), d2, _dragPlane, out Vector3 hit))
            {
                Vector3 target = hit + _dragOffset;
                Vector3 snapped = Snap(target) with { Y = PositionOf(_selUid).Y };
                if (Vector3.DistanceSquared(snapped, PositionOf(_selUid)) > 1e-6f)
                    SetPosition(_selUid, snapped);
            }
        }
    }

    // =====================================================================================================
    // Gizmo (brushes and props)
    // =====================================================================================================

    /// <summary>Move (grid snapped), rotate (15 deg snaps) and scale for the selected brush (its size in metres) or prop (its scale).</summary>
    public TransformGizmo Gizmo { get; } = new() { ShowScale = true, Local = true, RotateSnapDegrees = 15f };

    private Vector3D<double> EyePosition => SkeletonHierarchy.IsAlive(_view.Camera)
        ? _view.Camera.Get<TransformComponent>().Position : _view.Focus;

    /// <summary>The selected object's transform for the gizmo (brushes and props only).</summary>
    public bool TryGizmoTarget(out Vector3 position, out Quaternion rotation, out Vector3 scale)
    {
        position = default; rotation = Quaternion.Identity; scale = Vector3.One;
        if (Selected is not { } e || _selKind is not (MapObjectKind.Brush or MapObjectKind.Prop)) return false;
        Vector3 euler = Proto.GetEuler(e);
        position = PositionOf(e);
        rotation = KeptRotation(euler, MapMath.Euler(euler));
        scale = _selKind == MapObjectKind.Brush ? Proto.Get<MapBrushComponent>(e).Size : Proto.Get<TransformComponent>(e).Scale;
        return true;
    }

    // The gizmo's last rotation and the Euler it was stored as. Euler is lossy (gimbal lock, 3-decimal rounding), so while the
    // stored Euler still matches, the gizmo keeps working on the exact quaternion instead of rebuilding it from the angles.
    private Quaternion _keptRotation = Quaternion.Identity;
    private Vector3 _keptEuler;
    private bool _hasKept;

    private Quaternion KeptRotation(Vector3 euler, Quaternion rebuilt) => _hasKept && _keptEuler == euler ? _keptRotation : rebuilt;

    /// <summary>Writes a gizmo result back into the selected brush or prop.</summary>
    public void ApplyGizmo(Vector3 position, Quaternion rotation, Vector3 scale)
    {
        Vector3 euler = QuaternionExtensions.ToEulerZYX(rotation) * (180f / MathF.PI);
        euler = new Vector3(MathF.Round(euler.X, 3), MathF.Round(euler.Y, 3), MathF.Round(euler.Z, 3));
        _keptRotation = Quaternion.Normalize(rotation); _keptEuler = euler; _hasKept = true;
        if (Selected is not { } e || _selKind is not (MapObjectKind.Brush or MapObjectKind.Prop)) return;
        SetPosition(e, position);
        Proto.SetEuler(e, euler);
        if (_selKind == MapObjectKind.Brush) Proto.Edit(e, (ref MapBrushComponent b) => b.Size = Vector3.Max(scale, new Vector3(0.05f)));
        else Proto.Edit(e, (ref TransformComponent t) => t.Scale = Vector3.Max(scale, new Vector3(0.01f)));
        Edited();
    }

    /// <summary>Runs the gizmo for the selection; true while the mouse is on (or dragging) one of its handles.</summary>
    private bool UpdateGizmo()
    {
        if (!TryGizmoTarget(out var position, out var rotation, out var scale)) return false;
        Gizmo.MoveSnap = Grid;
        // Brush sizes are metres (snap to half the grid); prop scales are multipliers.
        bool brush = _selKind == MapObjectKind.Brush;
        Gizmo.ScaleSnap = brush ? Grid * 0.5f : 0.05f;
        Gizmo.MinScale = brush ? 0.05f : 0.01f;
        var pos = position.ToDouble();
        var rot = rotation;
        if (Gizmo.Update(ref pos, ref rot, ref scale, EyePosition, !Input.IsMouseCapturedByUi))
            ApplyGizmo(pos.ToFloat(), rot, scale);
        return Gizmo.Dragging || Gizmo.Hover != TransformGizmo.Handle.None;
    }

    /// <summary>The world axis (X or Z) closest to a flat direction, so nudges stay on the grid.</summary>
    private static Vector3 Axis(Vector3 flat) =>
        MathF.Abs(flat.X) >= MathF.Abs(flat.Z) ? new Vector3(MathF.Sign(flat.X), 0, 0) : new Vector3(0, 0, MathF.Sign(flat.Z));

    private static bool RayPlane(Vector3 origin, Vector3 dir, float height, out Vector3 hit)
    {
        hit = default;
        if (MathF.Abs(dir.Y) < 1e-4f) return false;
        float t = (height - origin.Y) / dir.Y;
        if (t <= 0f || t > 1000f) return false;
        hit = origin + dir * t;
        return true;
    }

    // =====================================================================================================
    // World
    // =====================================================================================================

    private void Rebuild()
    {
        _worldDirty = false;
        _maps.Load(_doc, _mapId, mapInit: false);
    }

    private void DrawOverlay()
    {
        if (!_overlay.IsAlive()) return;
        _view.BeginDots(_overlay);

        // Ground grid around the focus (a line every 4 grid steps; dotted where geometry stands on it).
        var focus = _view.Focus.ToFloat();
        float step = MathF.Max(1f, Grid * 4f);
        float cx = MathF.Round(focus.X / step) * step, cz = MathF.Round(focus.Z / step) * step;
        for (int k = -6; k <= 6; k++)
        {
            _view.Line(_overlay, new Vector3D<double>(cx + k * step, 0.02, cz - 6 * step), new Vector3D<double>(cx + k * step, 0.02, cz + 6 * step), GridColor, 1, 2f);
            _view.Line(_overlay, new Vector3D<double>(cx - 6 * step, 0.02, cz + k * step), new Vector3D<double>(cx + 6 * step, 0.02, cz + k * step), GridColor, 1, 2f);
        }

        foreach (var e in Objects())
        {
            bool sel = e.Uid == _selUid;
            var kind = KindOf(e);
            Vector3 position = PositionOf(e);
            var rot = MapMath.Euler(Proto.GetEuler(e));
            switch (kind)
            {
                case MapObjectKind.Lane:
                {
                    var l = Proto.Get<LaneTrackComponent>(e);
                    Vector3 along = Vector3.Transform(Vector3.UnitX, rot), across = Vector3.Transform(Vector3.UnitZ, rot);
                    float half = l.HalfLength > 0 ? l.HalfLength : 20f;
                    for (int lane = 0; lane < l.LaneCount; lane++)
                    {
                        float off = (lane - (l.LaneCount - 1) * 0.5f) * l.LaneWidth;
                        Vector3 c = position + across * off + Vector3.UnitY * 0.05f;
                        _view.Line(_overlay, (c - along * half).ToDouble(), (c + along * half).ToDouble(), sel ? SelectColor : LaneColor, (int)Math.Clamp(half * 2, 8, 60), sel ? 3f : 2f);
                    }
                    _view.Dot(_overlay, position.ToDouble(), sel ? SelectColor : LaneColor, 9f);
                    if (l.HalfLength <= 0) break;
                    float width = l.LaneCount * l.LaneWidth * 0.5f;
                    foreach (int side in new[] { -1, 1 })
                    {
                        Vector3 c = position + along * (half * side) + Vector3.UnitY * 0.05f;
                        bool arena = ResolvedEnd(e, side) == LaneEndMode.Arena;
                        var end = arena ? ArenaEndColor : BlockEndColor;
                        _view.Line(_overlay, (c - across * width).ToDouble(), (c + across * width).ToDouble(), end, 12, 3f);
                        if (arena) _view.Line(_overlay, c.ToDouble(), (c + along * (side * 1.5f)).ToDouble(), end, 6, 2f);
                    }
                    break;
                }
                case MapObjectKind.Zone:
                    Box(position, rot, Proto.Get<FreeRoamZoneComponent>(e).HalfExtents, sel ? SelectColor : ZoneColor, sel ? 3f : 2f);
                    _view.Dot(_overlay, position.ToDouble(), sel ? SelectColor : ZoneColor, 9f);
                    break;
                case MapObjectKind.Spawn:
                {
                    var color = sel ? SelectColor : Proto.Get<SpawnPointComponent>(e).Kind switch { SpawnKind.Enemy => EnemySpawnColor, SpawnKind.Item => ItemSpawnColor, _ => PlayerSpawnColor };
                    Vector3 f = Vector3.Transform(Vector3.UnitZ, rot);
                    _view.Line(_overlay, position.ToDouble(), (position + Vector3.UnitY * 1.8f).ToDouble(), color, 8, 4f);
                    _view.Line(_overlay, (position + Vector3.UnitY * 0.1f).ToDouble(), (position + Vector3.UnitY * 0.1f + f * 1.2f).ToDouble(), color, 6, 3f);
                    _view.Dot(_overlay, position.ToDouble(), color, 10f);
                    break;
                }
                case MapObjectKind.Prop:
                {
                    var color = sel ? SelectColor : PropColor;
                    _view.Line(_overlay, (position - Vector3.UnitX * 0.5f).ToDouble(), (position + Vector3.UnitX * 0.5f).ToDouble(), color, 4, 3f);
                    _view.Line(_overlay, (position - Vector3.UnitZ * 0.5f).ToDouble(), (position + Vector3.UnitZ * 0.5f).ToDouble(), color, 4, 3f);
                    _view.Dot(_overlay, position.ToDouble(), color, 8f);
                    break;
                }
                case MapObjectKind.Brush when sel:
                    Box(position, rot, Proto.Get<MapBrushComponent>(e).Size * 0.5f + new Vector3(0.02f), SelectColor, 3f);
                    break;
            }
        }

        if (TryGizmoTarget(out var gp, out var gr, out _)) Gizmo.Draw(_view.Pen, gp.ToDouble(), gr, EyePosition);

        _view.EndDots();
    }

    private void Box(Vector3 center, Quaternion rotation, Vector3 half, Vector4 color, float size)
    {
        Vector3 Corner(int i) => center + Vector3.Transform(new Vector3((i & 1) != 0 ? half.X : -half.X, (i & 2) != 0 ? half.Y : -half.Y, (i & 4) != 0 ? half.Z : -half.Z), rotation);
        for (int i = 0; i < 8; i++)
            for (int bit = 1; bit <= 4; bit <<= 1)
            {
                int j = i | bit;
                if (j == i) continue;
                float len = Vector3.Distance(Corner(i), Corner(j));
                _view.Line(_overlay, Corner(i).ToDouble(), Corner(j).ToDouble(), color, (int)Math.Clamp(len * 2f, 2, 40), size);
            }
    }

    // =====================================================================================================
    // Properties
    // =====================================================================================================

    private void BuildProps()
    {
        _props.Clear();
        if (Selected is not { } e) return;
        float g() => Grid;
        string F(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        void Vec(string name, Func<Vector3> get, Action<Vector3> set, Func<float> unit, float min = float.MinValue)
        {
            _props.Add(Prop(name + " X", () => F(get().X), s => set(get() with { X = MathF.Max(min, get().X + s * unit()) }), v => set(get() with { X = MathF.Max(min, v) })));
            _props.Add(Prop(name + " Y", () => F(get().Y), s => set(get() with { Y = MathF.Max(min, get().Y + s * unit()) }), v => set(get() with { Y = MathF.Max(min, v) })));
            _props.Add(Prop(name + " Z", () => F(get().Z), s => set(get() with { Z = MathF.Max(min, get().Z + s * unit()) }), v => set(get() with { Z = MathF.Max(min, v) })));
        }
        float Num(float v, float lo, float hi) => Math.Clamp(v, lo, hi);
        Vector3 Euler() => Proto.GetEuler(e);
        void SetEuler(Vector3 v) => Proto.SetEuler(e, new Vector3(Wrap(v.X), Wrap(v.Y), Wrap(v.Z)));
        void Yaw(float unit) => _props.Add(Prop("Yaw", () => F(Euler().Y), s => SetEuler(Euler() with { Y = Euler().Y + s * unit }), v => SetEuler(Euler() with { Y = v })));
        bool Known(string typed, Action<string> set)
        {
            var hit = _allProtos.FirstOrDefault(x => string.Equals(x, typed, StringComparison.OrdinalIgnoreCase));
            if (hit == null) return false;
            set(hit);
            return true;
        }

        // An optional readable name; the uid is what identifies the entity.
        _props.Add(Prop("Name", () => NameOf(e).Length == 0 ? "(none)" : NameOf(e), _ => { }, null, t => { SetName(e, t.Trim()); return true; }));
        Vec("Position", () => PositionOf(e), v => SetPosition(e, v), g);

        switch (_selKind)
        {
            case MapObjectKind.Brush:
            {
                MapBrushComponent B() => Proto.Get<MapBrushComponent>(e);
                void Set(ComponentEdit<MapBrushComponent> edit) => Proto.Edit(e, edit);
                Vec("Size", () => B().Size, v => Set((ref MapBrushComponent b) => b.Size = v), g, 0.05f);
                Vec("Rotation", Euler, SetEuler, () => 5f);
                _props.Add(Prop("Colour", () => Palette.FirstOrDefault(p => p.Color == B().Color).Name ?? "custom", s =>
                {
                    int at = Array.FindIndex(Palette, p => p.Color == B().Color);
                    var next = Palette[((at < 0 ? 0 : at) + Math.Sign(s) + Palette.Length) % Palette.Length].Color;
                    Set((ref MapBrushComponent b) => b.Color = next);
                }));
                void Channel(string name, Func<Vector4, float> get, Func<Vector4, float, Vector4> with)
                {
                    void Put(float v) { var color = with(B().Color, Num(v, 0f, 1f)); Set((ref MapBrushComponent b) => b.Color = color); }
                    _props.Add(Prop(name, () => F(get(B().Color)), s => Put(get(B().Color) + s * 0.05f), Put));
                }
                Channel("Colour R", c => c.X, (c, v) => c with { X = v });
                Channel("Colour G", c => c.Y, (c, v) => c with { Y = v });
                Channel("Colour B", c => c.Z, (c, v) => c with { Z = v });
                Channel("Opacity", c => c.W, (c, v) => c with { W = v });
                _props.Add(Prop("Tag", () => B().Tag.ToString(), s => Set((ref MapBrushComponent b) => b.Tag = (BrushTag)(((int)b.Tag + Math.Sign(s) + 6) % 6))));
                _props.Add(Prop("Collide", () => B().Collide ? "yes" : "no", _ => Set((ref MapBrushComponent b) => b.Collide = !b.Collide)));
                _props.Add(Prop("Visible", () => B().Visible ? "yes" : "no", _ => Set((ref MapBrushComponent b) => b.Visible = !b.Visible)));
                break;
            }
            case MapObjectKind.Lane:
            {
                LaneTrackComponent L() => Proto.Get<LaneTrackComponent>(e);
                void Set(ComponentEdit<LaneTrackComponent> edit) => Proto.Edit(e, edit);
                void Count(int v) => Set((ref LaneTrackComponent l) => l.LaneCount = Math.Clamp(v, 1, 9));
                void Width(float v) => Set((ref LaneTrackComponent l) => l.LaneWidth = MathF.Max(0.4f, v));
                void Half(float v) => Set((ref LaneTrackComponent l) => l.HalfLength = MathF.Max(0f, v));
                Yaw(5f);
                _props.Add(Prop("Lanes", () => L().LaneCount.ToString(), s => Count(L().LaneCount + Math.Sign(s)), v => Count((int)MathF.Round(v))));
                _props.Add(Prop("Lane width", () => F(L().LaneWidth), s => Width(L().LaneWidth + s * 0.1f), Width));
                _props.Add(Prop("Half length", () => L().HalfLength <= 0 ? "endless" : F(L().HalfLength), s => Half(L().HalfLength + s * g()), Half));
                _props.Add(Prop("-X end", () => EndLabel(e, -1), s => Set((ref LaneTrackComponent l) => l.EndMin = NextEnd(l.EndMin, s))));
                _props.Add(Prop("+X end", () => EndLabel(e, +1), s => Set((ref LaneTrackComponent l) => l.EndMax = NextEnd(l.EndMax, s))));
                break;
            }
            case MapObjectKind.Zone:
                Vec("Half extents", () => Proto.Get<FreeRoamZoneComponent>(e).HalfExtents, v => Proto.Edit(e, (ref FreeRoamZoneComponent z) => z.HalfExtents = v), g, 0.5f);
                Yaw(5f);
                break;
            case MapObjectKind.Spawn:
            {
                SpawnPointComponent S() => Proto.Get<SpawnPointComponent>(e);
                void Set(ComponentEdit<SpawnPointComponent> edit) => Proto.Edit(e, edit);
                void Team(int v) => Set((ref SpawnPointComponent s) => s.Team = Math.Clamp(v, 0, 8));
                Yaw(15f);
                _props.Add(Prop("Kind", () => S().Kind.ToString(), d => Set((ref SpawnPointComponent s) => s.Kind = (SpawnKind)(((int)s.Kind + Math.Sign(d) + 3) % 3))));
                _props.Add(Prop("Team", () => S().Team.ToString(), d => Team(S().Team + Math.Sign(d)), v => Team((int)MathF.Round(v))));
                _props.Add(Prop("Prototype", () => S().Prototype.Length == 0 ? "(default)" : S().Prototype, d =>
                {
                    var next = Cycle(S().Kind == SpawnKind.Item ? _allProtos : _characterProtos, S().Prototype, Math.Sign(d), allowEmpty: true);
                    Set((ref SpawnPointComponent s) => s.Prototype = next);
                }, null, t => Known(t, hit => Set((ref SpawnPointComponent s) => s.Prototype = hit))));
                break;
            }
            case MapObjectKind.Prop:
            {
                Vector3 Scale() => Proto.Get<TransformComponent>(e).Scale;
                void SetScale(Vector3 v) => Proto.Edit(e, (ref TransformComponent t) => t.Scale = v);
                Vec("Rotation", Euler, SetEuler, () => 5f);
                _props.Add(Prop("Scale", () => F(Scale().X), s => SetScale(new Vector3(MathF.Max(0.05f, Scale().X + s * 0.1f))), v => SetScale(new Vector3(MathF.Max(0.05f, v)))));
                Vec("Scale", Scale, SetScale, () => 0.1f, 0.05f);
                _props.Add(Prop("Prototype", () => e.Proto, d => e.Proto = Cycle(_allProtos, e.Proto, Math.Sign(d), allowEmpty: false),
                    null, t => Known(t, hit => e.Proto = hit)));
                break;
            }
        }
        _propIndex = Math.Clamp(_propIndex, 0, Math.Max(0, _props.Count - 1));
    }

    private static string Cycle(List<string> list, string current, int dir, bool allowEmpty)
    {
        var options = allowEmpty ? new List<string> { string.Empty }.Concat(list).ToList() : list;
        if (options.Count == 0) return current;
        int at = options.FindIndex(o => string.Equals(o, current, StringComparison.OrdinalIgnoreCase));
        return options[((at < 0 ? 0 : at) + dir + options.Count) % options.Count];
    }

    /// <summary>Steps a property of the selection by name (tests, console).</summary>
    public bool StepProperty(string name, int steps)
    {
        int at = _props.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return false;
        _props[at].Step(steps);
        Edited();
        return true;
    }

    public IEnumerable<string> PropertyNames => _props.Select(p => p.Name);
    /// <summary>The property table's row widgets (tests).</summary>
    public IReadOnlyList<Entity> PropertyRowWidgets => _table?.RowWidgets ?? Array.Empty<Entity>();
    /// <summary>A property's shown value by name (tests, console).</summary>
    public string PropertyValue(string name) => _props.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Show() ?? string.Empty;

    // =====================================================================================================
    // UI
    // =====================================================================================================

    private void RefreshUi()
    {
        _uiDirty = false;
        SetText(_status, _statusText);
        string file = _files.Count > 0 && _fileIndex < _files.Count ? _files[_fileIndex].FileName : "(no maps)";
        SetText(_mapLabel, file);
        SetText(_selLabel, _selKind == null ? "Nothing selected (click an object)" : Describe(_selUid));
        if (_props.Count > 0 && _propIndex < _props.Count)
        {
            SetText(_propLabel, _props[_propIndex].Name);
            SetText(_valueLabel, _props[_propIndex].Show());
        }
        else
        {
            SetText(_propLabel, "-");
            SetText(_valueLabel, string.Empty);
        }
        SetText(_gridLabel, $"Grid {Grid:0.##} m (G)");
        SetText(_stepButton, _coarse ? "Step x10" : "Step x1");
        var counts = Objects().GroupBy(e => KindOf(e)!.Value).ToDictionary(k => k.Key, k => k.Count());
        int Count(MapObjectKind kind) => counts.GetValueOrDefault(kind);
        SetText(_countLabel, $"{_mapId}{(_unsaved ? " *" : string.Empty)}: {Count(MapObjectKind.Brush)} boxes, {Count(MapObjectKind.Lane)} lanes, {Count(MapObjectKind.Zone)} zones, {Count(MapObjectKind.Spawn)} spawns, {Count(MapObjectKind.Prop)} props");
    }

    private void SetStatus(string text)
    {
        _statusText = text;
        _uiDirty = true;
        LogInfo(text);
    }

    private static string GetText(Entity widget) =>
        widget.IsAlive() && widget.Has<WidgetTextComponent>() ? widget.Get<WidgetTextComponent>().Text ?? string.Empty : string.Empty;

    private static void SetText(Entity widget, string text)
    {
        if (widget.IsAlive() && widget.Has<WidgetTextComponent>()) widget.Get<WidgetTextComponent>().Text = text;
    }
}
