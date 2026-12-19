using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.Networking;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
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
    private int _selIndex = -1;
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
    public int SelectedIndex => _selIndex;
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
            _allProtos.Add(id);
            var p = Proto.TryGetEntityPrototype(id);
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
        if (_doc.ObjectCount == 0 && _mapId == NewMapId)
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
        Select(null, -1);
        _unsaved = false;
        _worldDirty = _uiDirty = true;
        SetText(_idInput, _mapId);
        SetText(_nameInput, _doc.Meta.Name);
        SetStatus($"Loaded {Path.GetFileName(path)} ({_doc.ObjectCount} objects).");
        return true;
    }

    public void NewMap()
    {
        _doc = new MapDocument();
        _doc.Meta.Format = MapDocument.CurrentFormat;
        _doc.Meta.Name = "New Map";
        _doc.Geometry.Add(new MapBrush { Id = "floor", Tag = BrushTag.Floor, Position = new Vector3(0, -0.25f, 0), Size = new Vector3(30, 0.5f, 14), Color = Palette[0].Color });
        _doc.Lanes.Add(new MapLane { Id = "main", HalfLength = 13f });
        _doc.Spawns.Add(new MapSpawn { Id = "p1", Kind = SpawnKind.Player, Position = new Vector3(-8, 0, 0), Yaw = 90 });
        _doc.Props.Add(new MapProp { Id = "sun", Proto = "LightSun", Position = new Vector3(0, 20, 0), Rotation = new Vector3(-50, 30, 0) });
        _doc.Props.Add(new MapProp { Id = "lamp", Proto = "Light", Position = new Vector3(0, 4, 3) });
        _mapId = UniqueFileId(NewMapId);
        Select(MapObjectKind.Brush, 0);
        _unsaved = true;
        _worldDirty = _uiDirty = true;
        SetText(_idInput, _mapId);
        SetText(_nameInput, _doc.Meta.Name);
        SetStatus("New map: a floor, a lane, a player spawn and lights. Save to write it.");
    }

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
        if (name.Length > 0) _doc.Meta.Name = name;
        if (string.IsNullOrWhiteSpace(_doc.Meta.Name)) _doc.Meta.Name = id;
        _doc.Meta.Format = MapDocument.CurrentFormat;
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
                _doc.Meta.Name = text.Trim();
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
                _doc.Lanes.Add(new MapLane { Id = UniqueId("lane", _doc.Lanes.Select(l => l.Id)), Position = Snap(PlacementPoint() with { Y = 0 }), HalfLength = 12f });
                Added(MapObjectKind.Lane, _doc.Lanes.Count - 1);
                break;
            case "map:add-zone":
                _doc.Zones.Add(new MapZone { Id = UniqueId("zone", _doc.Zones.Select(z => z.Id)), Position = Snap(PlacementPoint() with { Y = 2 }) });
                Added(MapObjectKind.Zone, _doc.Zones.Count - 1);
                break;
            case "map:add-player":
            case "map:add-enemy":
                bool enemy = action == "map:add-enemy";
                _doc.Spawns.Add(new MapSpawn
                {
                    Id = UniqueId(enemy ? "enemy" : "player", _doc.Spawns.Select(s => s.Id)),
                    Kind = enemy ? SpawnKind.Enemy : SpawnKind.Player,
                    Position = Snap(PlacementPoint()),
                    Team = enemy ? 1 : 0,
                    Prototype = enemy ? (_characterProtos.FirstOrDefault(p => p == "ArmoredFoe") ?? _characterProtos.FirstOrDefault() ?? string.Empty) : string.Empty
                });
                Added(MapObjectKind.Spawn, _doc.Spawns.Count - 1);
                break;
            case "map:add-prop":
                _doc.Props.Add(new MapProp { Id = UniqueId("prop", _doc.Props.Select(p => p.Id)), Proto = _allProtos.Contains("Light") ? "Light" : _allProtos.FirstOrDefault() ?? string.Empty, Position = Snap(PlacementPoint() with { Y = 3 }) });
                Added(MapObjectKind.Prop, _doc.Props.Count - 1);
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
    private LaneEndMode ResolvedEnd(MapLane l, int side)
    {
        var track = new LaneTrackComponent { LaneCount = l.LaneCount, LaneWidth = l.LaneWidth, HalfLength = l.HalfLength, EndMin = l.EndMin, EndMax = l.EndMax };
        var zones = _doc.Zones.Select(z => (z.Position, MapMath.Yaw(z.Yaw), z.HalfExtents)).ToList();
        return LaneMath.ResolveEnd(track, l.Position, MapMath.Yaw(l.Yaw), side, zones);
    }

    private string EndLabel(MapLane l, int side)
    {
        var m = side < 0 ? l.EndMin : l.EndMax;
        return m == LaneEndMode.Auto ? $"Auto ({ResolvedEnd(l, side)})" : m.ToString();
    }

    private static string UniqueId(string prefix, IEnumerable<string> existing)
    {
        var set = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        for (int i = 1; ; i++) if (!set.Contains(prefix + i)) return prefix + i;
    }

    private void AddBrush(BrushTag tag, Vector3 size, Vector4 color, float centerY, Vector3 rotation = default)
    {
        var p = Snap(PlacementPoint());
        _doc.Geometry.Add(new MapBrush
        {
            Id = UniqueId(tag.ToString().ToLowerInvariant(), _doc.Geometry.Select(g => g.Id)),
            Tag = tag,
            Position = new Vector3(p.X, p.Y + centerY, p.Z),
            Rotation = rotation,
            Size = size,
            Color = color
        });
        Added(MapObjectKind.Brush, _doc.Geometry.Count - 1);
    }

    private void Added(MapObjectKind kind, int index)
    {
        Select(kind, index);
        Edited();
        SetStatus($"Added {Describe(kind, index)}.");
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
        Vector3 eye = SkeletonHierarchy.IsAlive(_view.Camera) ? _view.Camera.Get<Shared.Components.TransformComponent>().Position.ToFloat() : Vector3.Zero;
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

    private IEnumerable<(MapObjectKind Kind, int Index)> AllObjects()
    {
        for (int i = 0; i < _doc.Geometry.Count; i++) yield return (MapObjectKind.Brush, i);
        for (int i = 0; i < _doc.Lanes.Count; i++) yield return (MapObjectKind.Lane, i);
        for (int i = 0; i < _doc.Zones.Count; i++) yield return (MapObjectKind.Zone, i);
        for (int i = 0; i < _doc.Spawns.Count; i++) yield return (MapObjectKind.Spawn, i);
        for (int i = 0; i < _doc.Props.Count; i++) yield return (MapObjectKind.Prop, i);
    }

    public void Select(MapObjectKind? kind, int index)
    {
        if (kind != null && (index < 0 || index >= CountOf(kind.Value))) { kind = null; index = -1; }
        bool changed = kind != _selKind || index != _selIndex;
        _selKind = kind;
        _selIndex = index;
        if (changed) _propIndex = 0;
        BuildProps();
        _uiDirty = true;
    }

    private int CountOf(MapObjectKind kind) => kind switch
    {
        MapObjectKind.Brush => _doc.Geometry.Count,
        MapObjectKind.Lane => _doc.Lanes.Count,
        MapObjectKind.Zone => _doc.Zones.Count,
        MapObjectKind.Spawn => _doc.Spawns.Count,
        MapObjectKind.Prop => _doc.Props.Count,
        _ => 0
    };

    private void CycleSelection(int dir)
    {
        var all = AllObjects().ToList();
        if (all.Count == 0) { Select(null, -1); return; }
        int at = _selKind == null ? -1 : all.FindIndex(o => o.Kind == _selKind && o.Index == _selIndex);
        int next = at < 0 ? (dir > 0 ? 0 : all.Count - 1) : (at + dir + all.Count) % all.Count;
        Select(all[next].Kind, all[next].Index);
    }

    private void Duplicate()
    {
        if (_selKind == null) return;
        Vector3 offset = new(Grid * 2f, 0, 0);
        switch (_selKind)
        {
            case MapObjectKind.Brush:
                var b = _doc.Geometry[_selIndex];
                _doc.Geometry.Add(new MapBrush { Id = UniqueId(b.Tag.ToString().ToLowerInvariant(), _doc.Geometry.Select(g => g.Id)), Tag = b.Tag, Position = b.Position + offset, Rotation = b.Rotation, Size = b.Size, Color = b.Color, Collide = b.Collide, Visible = b.Visible });
                Added(MapObjectKind.Brush, _doc.Geometry.Count - 1);
                break;
            case MapObjectKind.Lane:
                var l = _doc.Lanes[_selIndex];
                _doc.Lanes.Add(new MapLane { Id = UniqueId("lane", _doc.Lanes.Select(x => x.Id)), Position = l.Position + offset, Yaw = l.Yaw, LaneCount = l.LaneCount, LaneWidth = l.LaneWidth, HalfLength = l.HalfLength, EndMin = l.EndMin, EndMax = l.EndMax });
                Added(MapObjectKind.Lane, _doc.Lanes.Count - 1);
                break;
            case MapObjectKind.Zone:
                var z = _doc.Zones[_selIndex];
                _doc.Zones.Add(new MapZone { Id = UniqueId("zone", _doc.Zones.Select(x => x.Id)), Position = z.Position + offset, Yaw = z.Yaw, HalfExtents = z.HalfExtents });
                Added(MapObjectKind.Zone, _doc.Zones.Count - 1);
                break;
            case MapObjectKind.Spawn:
                var s = _doc.Spawns[_selIndex];
                _doc.Spawns.Add(new MapSpawn { Id = UniqueId(s.Kind.ToString().ToLowerInvariant(), _doc.Spawns.Select(x => x.Id)), Kind = s.Kind, Position = s.Position + offset, Yaw = s.Yaw, Team = s.Team, Prototype = s.Prototype });
                Added(MapObjectKind.Spawn, _doc.Spawns.Count - 1);
                break;
            case MapObjectKind.Prop:
                var p = _doc.Props[_selIndex];
                _doc.Props.Add(new MapProp { Id = UniqueId("prop", _doc.Props.Select(x => x.Id)), Proto = p.Proto, Position = p.Position + offset, Rotation = p.Rotation, Scale = p.Scale, Components = p.Components.Select(c => new Dictionary<string, object>(c)).ToList() });
                Added(MapObjectKind.Prop, _doc.Props.Count - 1);
                break;
        }
    }

    private void Delete()
    {
        if (_selKind == null) return;
        string what = Describe(_selKind.Value, _selIndex);
        switch (_selKind)
        {
            case MapObjectKind.Brush: _doc.Geometry.RemoveAt(_selIndex); break;
            case MapObjectKind.Lane: _doc.Lanes.RemoveAt(_selIndex); break;
            case MapObjectKind.Zone: _doc.Zones.RemoveAt(_selIndex); break;
            case MapObjectKind.Spawn: _doc.Spawns.RemoveAt(_selIndex); break;
            case MapObjectKind.Prop: _doc.Props.RemoveAt(_selIndex); break;
        }
        var kind = _selKind.Value;
        Select(CountOf(kind) > 0 ? kind : null, Math.Min(_selIndex, CountOf(kind) - 1));
        Edited();
        SetStatus($"Deleted {what}.");
    }

    private void FocusSelection()
    {
        if (_selKind == null) { _view.FocusOffset = Vector3.Zero; return; }
        _view.FocusOffset = PositionOf(_selKind.Value, _selIndex);
    }

    public Vector3 PositionOf(MapObjectKind kind, int index) => kind switch
    {
        MapObjectKind.Brush => _doc.Geometry[index].Position,
        MapObjectKind.Lane => _doc.Lanes[index].Position,
        MapObjectKind.Zone => _doc.Zones[index].Position,
        MapObjectKind.Spawn => _doc.Spawns[index].Position,
        MapObjectKind.Prop => _doc.Props[index].Position,
        _ => Vector3.Zero
    };

    public void SetPosition(MapObjectKind kind, int index, Vector3 p)
    {
        switch (kind)
        {
            case MapObjectKind.Brush: _doc.Geometry[index].Position = p; break;
            case MapObjectKind.Lane: _doc.Lanes[index].Position = p; break;
            case MapObjectKind.Zone: _doc.Zones[index].Position = p; break;
            case MapObjectKind.Spawn: _doc.Spawns[index].Position = p; break;
            case MapObjectKind.Prop: _doc.Props[index].Position = p; break;
        }
        Edited();
    }

    private void Rotate(float degrees)
    {
        if (_selKind == null) return;
        switch (_selKind)
        {
            case MapObjectKind.Brush: var b = _doc.Geometry[_selIndex]; b.Rotation = b.Rotation with { Y = Wrap(b.Rotation.Y + degrees) }; break;
            case MapObjectKind.Lane: _doc.Lanes[_selIndex].Yaw = Wrap(_doc.Lanes[_selIndex].Yaw + degrees); break;
            case MapObjectKind.Zone: _doc.Zones[_selIndex].Yaw = Wrap(_doc.Zones[_selIndex].Yaw + degrees); break;
            case MapObjectKind.Spawn: _doc.Spawns[_selIndex].Yaw = Wrap(_doc.Spawns[_selIndex].Yaw + degrees); break;
            case MapObjectKind.Prop: var p = _doc.Props[_selIndex]; p.Rotation = p.Rotation with { Y = Wrap(p.Rotation.Y + degrees) }; break;
        }
        Edited();
    }

    private static float Wrap(float deg)
    {
        deg %= 360f;
        if (deg > 180f) deg -= 360f;
        if (deg <= -180f) deg += 360f;
        return deg;
    }

    public string Describe(MapObjectKind kind, int index)
    {
        if (index < 0 || index >= CountOf(kind)) return "nothing";
        return kind switch
        {
            MapObjectKind.Brush => $"{_doc.Geometry[index].Tag} '{_doc.Geometry[index].Id}'",
            MapObjectKind.Lane => $"lane track '{_doc.Lanes[index].Id}'",
            MapObjectKind.Zone => $"free-roam zone '{_doc.Zones[index].Id}'",
            MapObjectKind.Spawn => $"{_doc.Spawns[index].Kind} spawn '{_doc.Spawns[index].Id}'",
            MapObjectKind.Prop => $"prop '{_doc.Props[index].Id}' ({_doc.Props[index].Proto})",
            _ => "object"
        };
    }

    /// <summary>Picks the object under the mouse: boxes by ray, everything else by on-screen distance to its marker.</summary>
    public bool Pick(Vector3D<double> rayOrigin, Vector3 rayDir, Vector2 mouse, out MapObjectKind kind, out int index)
    {
        kind = MapObjectKind.Brush;
        index = -1;
        float best = float.MaxValue;
        Vector3 o = rayOrigin.ToFloat();

        // Markers first: they sit on top of the floor boxes and are small, so they win within 16 px.
        float bestPx = 16f;
        foreach (var (k, i) in AllObjects())
        {
            if (k == MapObjectKind.Brush) continue;
            if (!EditorViewport.TryProject(PositionOf(k, i).ToDouble(), out Vector2 screen)) continue;
            float px = Vector2.Distance(screen, mouse);
            if (px < bestPx) { bestPx = px; kind = k; index = i; }
        }
        if (index >= 0) return true;

        for (int i = 0; i < _doc.Geometry.Count; i++)
        {
            var b = _doc.Geometry[i];
            if (MapMath.RayBox(o, rayDir, b.Position, b.Orientation, b.Size * 0.5f, 1000f, out float d, out _) && d < best)
            {
                best = d;
                kind = MapObjectKind.Brush;
                index = i;
            }
        }
        return index >= 0;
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
                    SetPosition(_selKind.Value, _selIndex, PositionOf(_selKind.Value, _selIndex) + nudge * Grid * (shift ? 4f : 1f));
            }
        }

        if (Input.IsMouseCapturedByUi && !_dragging && !Gizmo.Dragging) return;

        // The selected brush or prop gets a move / rotate / scale gizmo; its handles win over picking and plane drags.
        if (!_dragging && UpdateGizmo()) return;

        if (Input.IsMouseButtonPressed(MouseButton.Left) && EditorViewport.TryMouseRay(out var origin, out var dir))
        {
            if (Pick(origin, dir, Input.MousePosition, out var kind, out int index))
            {
                Select(kind, index);
                // Drag on the object's own height plane.
                _dragPlane = PositionOf(kind, index).Y;
                if (RayPlane(origin.ToFloat(), dir, _dragPlane, out Vector3 hit))
                {
                    _dragOffset = PositionOf(kind, index) - hit;
                    _dragging = true;
                }
                SetStatus($"Selected {Describe(kind, index)}.");
            }
            else Select(null, -1);
        }

        if (_dragging)
        {
            if (!Input.IsMouseButtonDown(MouseButton.Left) || _selKind == null) { _dragging = false; return; }
            if (EditorViewport.TryMouseRay(out var o2, out var d2) && RayPlane(o2.ToFloat(), d2, _dragPlane, out Vector3 hit))
            {
                Vector3 target = hit + _dragOffset;
                Vector3 snapped = Snap(target) with { Y = PositionOf(_selKind.Value, _selIndex).Y };
                if (Vector3.DistanceSquared(snapped, PositionOf(_selKind.Value, _selIndex)) > 1e-6f)
                    SetPosition(_selKind.Value, _selIndex, snapped);
            }
        }
    }

    // =====================================================================================================
    // Gizmo (brushes and props)
    // =====================================================================================================

    /// <summary>Move (grid snapped), rotate (15 deg snaps) and scale for the selected brush (its size in metres) or prop (its scale).</summary>
    public TransformGizmo Gizmo { get; } = new() { ShowScale = true, Local = true, RotateSnapDegrees = 15f };

    private Vector3D<double> EyePosition => SkeletonHierarchy.IsAlive(_view.Camera)
        ? _view.Camera.Get<Shared.Components.TransformComponent>().Position : _view.Focus;

    /// <summary>The selected object's transform for the gizmo (brushes and props only).</summary>
    public bool TryGizmoTarget(out Vector3 position, out Quaternion rotation, out Vector3 scale)
    {
        position = default; rotation = Quaternion.Identity; scale = Vector3.One;
        switch (_selKind)
        {
            case MapObjectKind.Brush when _selIndex >= 0 && _selIndex < _doc.Geometry.Count:
                var b = _doc.Geometry[_selIndex];
                position = b.Position; rotation = KeptRotation(b.Rotation, b.Orientation); scale = b.Size;
                return true;
            case MapObjectKind.Prop when _selIndex >= 0 && _selIndex < _doc.Props.Count:
                var p = _doc.Props[_selIndex];
                position = p.Position; rotation = KeptRotation(p.Rotation, MapMath.Euler(p.Rotation)); scale = p.Scale;
                return true;
        }
        return false;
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
        switch (_selKind)
        {
            case MapObjectKind.Brush:
                var b = _doc.Geometry[_selIndex];
                b.Position = position; b.Rotation = euler; b.Size = Vector3.Max(scale, new Vector3(0.05f));
                break;
            case MapObjectKind.Prop:
                var p = _doc.Props[_selIndex];
                p.Position = position; p.Rotation = euler; p.Scale = Vector3.Max(scale, new Vector3(0.01f));
                break;
            default: return;
        }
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
        _maps.Load(_doc, _mapId, spawnCharacters: false);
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

        for (int i = 0; i < _doc.Lanes.Count; i++)
        {
            var l = _doc.Lanes[i];
            bool sel = _selKind == MapObjectKind.Lane && _selIndex == i;
            var rot = MapMath.Yaw(l.Yaw);
            Vector3 along = Vector3.Transform(Vector3.UnitX, rot), across = Vector3.Transform(Vector3.UnitZ, rot);
            float half = l.HalfLength > 0 ? l.HalfLength : 20f;
            for (int lane = 0; lane < l.LaneCount; lane++)
            {
                float off = (lane - (l.LaneCount - 1) * 0.5f) * l.LaneWidth;
                Vector3 c = l.Position + across * off + Vector3.UnitY * 0.05f;
                _view.Line(_overlay, (c - along * half).ToDouble(), (c + along * half).ToDouble(), sel ? SelectColor : LaneColor, (int)Math.Clamp(half * 2, 8, 60), sel ? 3f : 2f);
            }
            _view.Dot(_overlay, l.Position.ToDouble(), sel ? SelectColor : LaneColor, 9f);
            if (l.HalfLength <= 0) continue;
            float width = l.LaneCount * l.LaneWidth * 0.5f;
            foreach (int side in new[] { -1, 1 })
            {
                Vector3 c = l.Position + along * (half * side) + Vector3.UnitY * 0.05f;
                bool arena = ResolvedEnd(l, side) == LaneEndMode.Arena;
                var color = arena ? ArenaEndColor : BlockEndColor;
                _view.Line(_overlay, (c - across * width).ToDouble(), (c + across * width).ToDouble(), color, 12, 3f);
                if (arena) _view.Line(_overlay, c.ToDouble(), (c + along * (side * 1.5f)).ToDouble(), color, 6, 2f);
            }
        }

        for (int i = 0; i < _doc.Zones.Count; i++)
        {
            var z = _doc.Zones[i];
            bool sel = _selKind == MapObjectKind.Zone && _selIndex == i;
            Box(z.Position, MapMath.Yaw(z.Yaw), z.HalfExtents, sel ? SelectColor : ZoneColor, sel ? 3f : 2f);
            _view.Dot(_overlay, z.Position.ToDouble(), sel ? SelectColor : ZoneColor, 9f);
        }

        for (int i = 0; i < _doc.Spawns.Count; i++)
        {
            var s = _doc.Spawns[i];
            bool sel = _selKind == MapObjectKind.Spawn && _selIndex == i;
            var color = sel ? SelectColor : s.Kind switch { SpawnKind.Enemy => EnemySpawnColor, SpawnKind.Item => ItemSpawnColor, _ => PlayerSpawnColor };
            Vector3 f = Vector3.Transform(Vector3.UnitZ, MapMath.Yaw(s.Yaw));
            _view.Line(_overlay, s.Position.ToDouble(), (s.Position + Vector3.UnitY * 1.8f).ToDouble(), color, 8, 4f);
            _view.Line(_overlay, (s.Position + Vector3.UnitY * 0.1f).ToDouble(), (s.Position + Vector3.UnitY * 0.1f + f * 1.2f).ToDouble(), color, 6, 3f);
            _view.Dot(_overlay, s.Position.ToDouble(), color, 10f);
        }

        for (int i = 0; i < _doc.Props.Count; i++)
        {
            var p = _doc.Props[i];
            bool sel = _selKind == MapObjectKind.Prop && _selIndex == i;
            var color = sel ? SelectColor : PropColor;
            _view.Line(_overlay, (p.Position - Vector3.UnitX * 0.5f).ToDouble(), (p.Position + Vector3.UnitX * 0.5f).ToDouble(), color, 4, 3f);
            _view.Line(_overlay, (p.Position - Vector3.UnitZ * 0.5f).ToDouble(), (p.Position + Vector3.UnitZ * 0.5f).ToDouble(), color, 4, 3f);
            _view.Dot(_overlay, p.Position.ToDouble(), color, 8f);
        }

        if (_selKind == MapObjectKind.Brush && _selIndex >= 0 && _selIndex < _doc.Geometry.Count)
        {
            var b = _doc.Geometry[_selIndex];
            Box(b.Position, b.Orientation, b.Size * 0.5f + new Vector3(0.02f), SelectColor, 3f);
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
        if (_selKind == null || _selIndex < 0) return;
        int i = _selIndex;
        float g() => Grid;
        string F(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        void Vec(string name, Func<Vector3> get, Action<Vector3> set, Func<float> unit, float min = float.MinValue)
        {
            _props.Add(Prop(name + " X", () => F(get().X), s => set(get() with { X = MathF.Max(min, get().X + s * unit()) }), v => set(get() with { X = MathF.Max(min, v) })));
            _props.Add(Prop(name + " Y", () => F(get().Y), s => set(get() with { Y = MathF.Max(min, get().Y + s * unit()) }), v => set(get() with { Y = MathF.Max(min, v) })));
            _props.Add(Prop(name + " Z", () => F(get().Z), s => set(get() with { Z = MathF.Max(min, get().Z + s * unit()) }), v => set(get() with { Z = MathF.Max(min, v) })));
        }
        // The id (typed; kept unique by the map's own rules on save).
        void Id(Func<string> get, Action<string> set) =>
            _props.Add(Prop("Id", () => get().Length == 0 ? "(none)" : get(), _ => { }, null, t => { set(t.Trim()); return true; }));
        float Num(float v, float lo, float hi) => Math.Clamp(v, lo, hi);

        switch (_selKind)
        {
            case MapObjectKind.Brush:
            {
                var b = _doc.Geometry[i];
                Id(() => b.Id, v => b.Id = v);
                Vec("Position", () => b.Position, v => b.Position = v, g);
                Vec("Size", () => b.Size, v => b.Size = v, g, 0.05f);
                Vec("Rotation", () => b.Rotation, v => b.Rotation = new Vector3(Wrap(v.X), Wrap(v.Y), Wrap(v.Z)), () => 5f);
                _props.Add(Prop("Colour", () => Palette.FirstOrDefault(p => p.Color == b.Color).Name ?? "custom", s =>
                {
                    int at = Array.FindIndex(Palette, p => p.Color == b.Color);
                    b.Color = Palette[((at < 0 ? 0 : at) + Math.Sign(s) + Palette.Length) % Palette.Length].Color;
                }));
                _props.Add(Prop("Colour R", () => F(b.Color.X), s => b.Color = b.Color with { X = Num(b.Color.X + s * 0.05f, 0f, 1f) }, v => b.Color = b.Color with { X = Num(v, 0f, 1f) }));
                _props.Add(Prop("Colour G", () => F(b.Color.Y), s => b.Color = b.Color with { Y = Num(b.Color.Y + s * 0.05f, 0f, 1f) }, v => b.Color = b.Color with { Y = Num(v, 0f, 1f) }));
                _props.Add(Prop("Colour B", () => F(b.Color.Z), s => b.Color = b.Color with { Z = Num(b.Color.Z + s * 0.05f, 0f, 1f) }, v => b.Color = b.Color with { Z = Num(v, 0f, 1f) }));
                _props.Add(Prop("Opacity", () => F(b.Color.W), s => b.Color = b.Color with { W = Num(b.Color.W + s * 0.05f, 0f, 1f) }, v => b.Color = b.Color with { W = Num(v, 0f, 1f) }));
                _props.Add(Prop("Tag", () => b.Tag.ToString(), s => b.Tag = (BrushTag)(((int)b.Tag + Math.Sign(s) + 6) % 6)));
                _props.Add(Prop("Collide", () => b.Collide ? "yes" : "no", _ => b.Collide = !b.Collide));
                _props.Add(Prop("Visible", () => b.Visible ? "yes" : "no", _ => b.Visible = !b.Visible));
                break;
            }
            case MapObjectKind.Lane:
            {
                var l = _doc.Lanes[i];
                Id(() => l.Id, v => l.Id = v);
                Vec("Position", () => l.Position, v => l.Position = v, g);
                _props.Add(Prop("Yaw", () => F(l.Yaw), s => l.Yaw = Wrap(l.Yaw + s * 5f), v => l.Yaw = Wrap(v)));
                _props.Add(Prop("Lanes", () => l.LaneCount.ToString(), s => l.LaneCount = Math.Clamp(l.LaneCount + Math.Sign(s), 1, 9), v => l.LaneCount = Math.Clamp((int)MathF.Round(v), 1, 9)));
                _props.Add(Prop("Lane width", () => F(l.LaneWidth), s => l.LaneWidth = MathF.Max(0.4f, l.LaneWidth + s * 0.1f), v => l.LaneWidth = MathF.Max(0.4f, v)));
                _props.Add(Prop("Half length", () => l.HalfLength <= 0 ? "endless" : F(l.HalfLength), s => l.HalfLength = MathF.Max(0f, l.HalfLength + s * g()), v => l.HalfLength = MathF.Max(0f, v)));
                _props.Add(Prop("-X end", () => EndLabel(l, -1), s => l.EndMin = NextEnd(l.EndMin, s)));
                _props.Add(Prop("+X end", () => EndLabel(l, +1), s => l.EndMax = NextEnd(l.EndMax, s)));
                break;
            }
            case MapObjectKind.Zone:
            {
                var z = _doc.Zones[i];
                Id(() => z.Id, v => z.Id = v);
                Vec("Position", () => z.Position, v => z.Position = v, g);
                Vec("Half extents", () => z.HalfExtents, v => z.HalfExtents = v, g, 0.5f);
                _props.Add(Prop("Yaw", () => F(z.Yaw), s => z.Yaw = Wrap(z.Yaw + s * 5f), v => z.Yaw = Wrap(v)));
                break;
            }
            case MapObjectKind.Spawn:
            {
                var sp = _doc.Spawns[i];
                Id(() => sp.Id, v => sp.Id = v);
                Vec("Position", () => sp.Position, v => sp.Position = v, g);
                _props.Add(Prop("Yaw", () => F(sp.Yaw), s => sp.Yaw = Wrap(sp.Yaw + s * 15f), v => sp.Yaw = Wrap(v)));
                _props.Add(Prop("Kind", () => sp.Kind.ToString(), s => sp.Kind = (SpawnKind)(((int)sp.Kind + Math.Sign(s) + 3) % 3)));
                _props.Add(Prop("Team", () => sp.Team.ToString(), s => sp.Team = Math.Clamp(sp.Team + Math.Sign(s), 0, 8), v => sp.Team = Math.Clamp((int)MathF.Round(v), 0, 8)));
                _props.Add(Prop("Prototype", () => sp.Prototype.Length == 0 ? "(default)" : sp.Prototype, s =>
                    sp.Prototype = Cycle(sp.Kind == SpawnKind.Item ? _allProtos : _characterProtos, sp.Prototype, Math.Sign(s), allowEmpty: true),
                    null, t => { var hit = _allProtos.FirstOrDefault(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase)); if (hit == null) return false; sp.Prototype = hit; return true; }));
                break;
            }
            case MapObjectKind.Prop:
            {
                var p = _doc.Props[i];
                Id(() => p.Id, v => p.Id = v);
                Vec("Position", () => p.Position, v => p.Position = v, g);
                Vec("Rotation", () => p.Rotation, v => p.Rotation = new Vector3(Wrap(v.X), Wrap(v.Y), Wrap(v.Z)), () => 5f);
                _props.Add(Prop("Scale", () => F(p.Scale.X), s => p.Scale = new Vector3(MathF.Max(0.05f, p.Scale.X + s * 0.1f)), v => p.Scale = new Vector3(MathF.Max(0.05f, v))));
                Vec("Scale", () => p.Scale, v => p.Scale = v, () => 0.1f, 0.05f);
                _props.Add(Prop("Prototype", () => p.Proto, s => p.Proto = Cycle(_allProtos, p.Proto, Math.Sign(s), allowEmpty: false),
                    null, t => { var hit = _allProtos.FirstOrDefault(x => string.Equals(x, t, StringComparison.OrdinalIgnoreCase)); if (hit == null) return false; p.Proto = hit; return true; }));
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
        SetText(_selLabel, _selKind == null ? "Nothing selected (click an object)" : Describe(_selKind.Value, _selIndex));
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
        SetText(_countLabel, $"{_mapId}{(_unsaved ? " *" : string.Empty)}: {_doc.Geometry.Count} boxes, {_doc.Lanes.Count} lanes, {_doc.Zones.Count} zones, {_doc.Spawns.Count} spawns, {_doc.Props.Count} props");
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
