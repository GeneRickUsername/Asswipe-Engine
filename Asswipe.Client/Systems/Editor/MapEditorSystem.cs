using System.Diagnostics;
using Asswipe.Client.Context;
using System.Globalization;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Spawning;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Maps;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Movement;
using Silk.NET.Input;
using Silk.NET.Maths;
using Asswipe.Client.Graphics.Overlay;

namespace Asswipe.Client.Systems.Editor;

/// <summary>What the Map Editor treats a map entity as, from its components.</summary>
public enum MapObjectKind : byte { Brush = 0, Lane, Zone, Spawn, Prop, Stamp }

/// <summary>
/// Drives the "MapEditor" screen (Editor Selector > Map Editor): builds and edits a <see cref="MapDocument"/> live in the
/// world through <see cref="MapSystem"/> (without spawning characters), and saves it to <c>Assets/Maps/&lt;id&gt;.yml</c>.
///
/// <list type="bullet">
/// <item><b>Files</b>: cycle the maps in the folder, load, new, save (Ctrl+S), and Play to test the saved map in
/// Single Player.</item>
/// <item><b>Placement</b>: the spawn menu (F7) puts things, parts of maps and stamped levels on the surface under the mouse, on the
/// grid. Click an object in the viewport to select it (boxes by ray,
/// markers by distance on screen), drag it with the left mouse on its own height plane, nudge it with the arrow keys
/// (camera-relative, PageUp/PageDown for height), turn it with [ and ], duplicate (Ctrl+D) or delete it (Delete).</item>
/// <item><b>Properties</b>: every field of the selected object (position, rotation or yaw, size, colour, tag, lane count and
/// width, zone extents, spawn kind, team and prototype...) through one stepper; Shift steps coarse.</item>
/// <item><b>Overlay</b>: lanes, zones, spawns (with facing) and props are drawn as dot wires over the 3D view; boxes render
/// as themselves, and the selection is outlined.</item>
/// </list>
///
/// Whoever edits is an admin ghost (<see cref="EditorGhostSystem"/>): movement keys, Space and Ctrl fly it, faster the further the view is
/// zoomed out. V looks around with the mouse until Alt is held. RMB orbit, MMB pan, wheel zoom, F frames the selection. A double click on
/// a stamped level goes into it (<see cref="MapEditorLevels"/>), Escape goes back.
/// </summary>
public sealed class MapEditorSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private SinglePlayerSystem _singlePlayer = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;
    [Dependency] private MapPatchSystem _patch = default!;
    [Dependency] private EditorGhostSystem _ghost = default!;
    [Dependency] private EditorStampSystem _stamps = default!;
    [Dependency] private LevelStampSystem _levelStamps = default!;
    [Dependency] private SpawnMenuSystem _spawn = default!;
    [Dependency] private SpawnSurfaceSystem _surface = default!;
    [Dependency] private MapSkyViewSystem _sky = default!;
    [Dependency] private SolarBodySystem _bodies = default!;
    [Dependency] private RailsSystem _rails = default!;

    public const string ScreenId = "MapEditor";
    public const string NewMapId = "NewMap";

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60;

    private MapEditorProperties _rows = null!;
    private MapEditorOverlay _painter = null!;
    private MapSpawnTarget _target = null!;
    private readonly MapEditorLevels _levels = new();
    private readonly TelescopicOriginController _telescopic = new();
    private string _lastBreadcrumb = string.Empty;
    private MapEditorRulesPrototype Rules => _surface.Rules;
    private PropertyTable? _table;
    private Entity _propTable = Entity.Null;

    private EditorViewport _view = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null;
    private Entity _status, _mapLabel, _idInput, _nameInput, _selLabel, _gridLabel, _countLabel, _timeButton, _handsButton, _flyButton, _whereLabel, _gizmoSpaceButton;
    private readonly Stack<string> _undo = new();
    private readonly Stack<string> _redo = new();
    private string _lastSnapshot = string.Empty;
    private bool _snapshotPending;
    private const int MaxUndoSteps = 50;
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    private MapDocument _doc = new();
    private string _mapId = NewMapId;
    private EditorDropdowns _drops = null!;
    private readonly List<int> _listed = new();
    private List<MapFiles.Entry> _files = new();
    private int _fileIndex;
    private MapObjectKind? _selKind;
    public string? SelectedBody { get; private set; }
    internal bool ShowOrbits => _view.Distance > MapEditorOverlay.SkyFrom || SelectedBody != null;
    private Vector3D<double>? _followBody;
    private int _selUid;
    private IReadOnlyList<PropertyTable.Row> _props => _rows.Rows;
    private int _propIndex;
    private int _gridIndex = 2;
    private bool _worldDirty = true;
    private bool _uiDirty = true;
    private bool _unsaved;
    private string _statusText = string.Empty;
    private bool _dragging;
    private bool _surfaceDrag;
    private Vector2 _stampDown;
    private bool _handedOff;
    private Vector3 _dragOffset;
    private float _dragPlane;
    private bool _looking, _bagWarned;
    private int _timeIndex;
    private readonly MapRuler _ruler = new();
    private readonly Stopwatch _sinceClick = Stopwatch.StartNew();

    public MapDocument Document => _doc;
    public string MapId => _mapId;
    public MapObjectKind? SelectedKind => _selKind;
    public int SelectedUid => _selUid;
    public bool Unsaved => _unsaved;
    public string StatusText => _statusText;
    public float Grid => Rules.Grids[Math.Clamp(_gridIndex, 0, Rules.Grids.Length - 1)];
    public MapEditorLevels Levels => _levels;
    public TelescopicOriginController Telescopic => _telescopic;
    public EditorViewport View => _view;

    /// <summary>The viewport overlay pen (line/point stats for tests).</summary>
    public OverlayPen OverlayPen => _view.Pen;

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, Vector3D<double>.Zero, "EditorOverlayDot") { MaxDistance = Rules.MaxDistance };
        _rows = new MapEditorProperties(this, Proto, Core.SystemRegistry.GetSystem<SolarBodySystem>());
        _painter = new MapEditorOverlay(this, Proto, _view, _stamps);
        _target = new MapSpawnTarget(this, Proto, _levelStamps);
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

        if (_followBody is { } previous && SelectedBody is { } id && _sky.Frame(id) is { } now)
        {
            _view.PreciseFocus += now.Focus - previous;
            _followBody = now.Focus;
        }
        Fly(deltaTime);
        _view.UpdateCamera(blockMouse: Gizmo.Dragging || _looking || _drops.IsOpen);
        if (_telescopic.Update(_bodies, _rails, EyePosition, _view.Focus, _view.Distance, out string? switchedTo))
        {
            _uiDirty = true;
            if (switchedTo != null)
                SetStatus($"Telescopic origin -> {switchedTo} ({_telescopic.Breadcrumb})");
            else
                SetStatus($"Telescopic origin -> System");
        }
        if (_telescopic.Breadcrumb != _lastBreadcrumb)
        {
            _lastBreadcrumb = _telescopic.Breadcrumb;
            _uiDirty = true;
        }
        HandleViewportInput();
        if (_snapshotPending && !_dragging && !Gizmo.Dragging) CommitUndoSnapshot();
        if (_handedOff || _root == Entity.Null) return;
        if (_ghost.Track(_doc, Rules.SettleSeconds, deltaTime)) TakenOrPut();
        if (_worldDirty) Rebuild();
        FollowGhost();
        _painter.Draw(_overlay, Objects(), _selUid, _ruler);
        if (_uiDirty) RefreshUi();
        _drops.Sync();
        _table?.Sync(_propTable, _props, _propIndex);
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
        _drops = new EditorDropdowns(Proto, _interaction, "map");
        _drops.Add("files", "MapLabel", ListFiles, () => _fileIndex, i => { _fileIndex = i; if (i >= 0 && i < _files.Count) LoadFile(_files[i].Id); _uiDirty = true; });
        _drops.Add("sel", "SelectionLabel", ListObjects, () => _listed.IndexOf(_selUid), i => Select(_listed[i]));
        _drops.Add("grid", "GridLabel", () => Rules.Grids.Select(GridText).ToList(), () => _gridIndex, i => _gridIndex = i);
        _drops.Add("time", "TimeButton", () => Rules.TimeSpeeds.Select(s => TimeText(s)).ToList(), () => _timeIndex, i => _timeIndex = i);
        _drops.Attach(root);
        _idInput = Proto.FindWidget(root, "MapIdInput");
        _nameInput = Proto.FindWidget(root, "MapNameInput");
        _selLabel = Proto.FindWidget(root, "SelectionLabel");
        _gridLabel = Proto.FindWidget(root, "GridLabel");
        _countLabel = Proto.FindWidget(root, "CountLabel");
        _propTable = Proto.FindWidget(root, "PropTable");
        _timeButton = Proto.FindWidget(root, "TimeButton");
        _handsButton = Proto.FindWidget(root, "HandsButton");
        _flyButton = Proto.FindWidget(root, "FlyButton");
        _whereLabel = Proto.FindWidget(root, "WhereLabel");
        _gizmoSpaceButton = Proto.FindWidget(root, "GizmoSpaceButton");
        (_table ??= new PropertyTable(Proto, _interaction, "map", visibleRows: 24)).Detach();

        // Boxes, lanes, spawn points and the like come from the spawn menu's own tab, and aren't picked as props.
        _rows.List(_spawn.MapOnly);

        // The editor owns the world while open: no single-player session.
        _singlePlayer.Leave();

        _view.EnsureCamera();
        RenderFrameContext.MapEditorView = true;
        _ghost.Enter();
        _spawn.Enter(ScreenId, _target);
        (_looking, _bagWarned) = (false, false);
        _telescopic.Reset();
        _lastBreadcrumb = string.Empty;
        int frozenIdx = Array.FindIndex(Rules.TimeSpeeds, s => s == 0.0);
        if (frozenIdx >= 0) _timeIndex = frozenIdx;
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

    private List<string> ListFiles()
    {
        string current = _files.ElementAtOrDefault(_fileIndex)?.Id ?? _mapId;
        RefreshFiles();
        if (_files.FindIndex(f => f.Id == current) is >= 0 and var selected) _fileIndex = selected;
        return _files.Select(f => f.FileName).ToList();
    }

    private List<string> ListObjects()
    {
        _listed.Clear();
        _listed.AddRange(Objects().Select(e => e.Uid));
        return _listed.Select(Describe).ToList();
    }

    private static string TimeText(double speed) => speed switch { 0 => "Time stands", 1 => "Time x1", var fast => $"Time x{fast:0}" };
    private static string GridText(float grid) => grid >= 1000f ? $"Grid {grid / 1000f:0} km" : $"Grid {grid:0.##} m";

    private void Detach()
    {
        if (_root == Entity.Null) return;
        _spawn.Leave();
        _ghost.Leave();
        if (_singlePlayer.ActiveMap.Length == 0) _maps.Unload();
        RenderFrameContext.MapEditorView = false;
        _drops.Detach();
        _view.Close();
        Free(false);
        _root = _overlay = _status = _mapLabel = _idInput = _nameInput = _selLabel = _gridLabel = _countLabel = _timeButton = _handsButton = _flyButton = _whereLabel = Entity.Null;
        _dragging = false;
    }

    private void RefreshFiles()
    {
        _files = MapFiles.List();
        _fileIndex = Math.Max(0, _files.FindIndex(f => f.Id == _mapId));
    }

    public bool LoadFile(string id)
    {
        _levels.Clear();
        return Read(id);
    }

    private bool Read(string id)
    {
        string? path = MapFiles.Resolve(id);
        if (path == null) { SetStatus($"No map '{id}'."); return false; }
        if (!MapSerializer.TryLoad(path, out var doc, out string error)) { SetStatus(error); return false; }
        Open(doc, Path.GetFileNameWithoutExtension(path));
        Select(0);
        _unsaved = false;
        _worldDirty = _uiDirty = true;
        SetText(_idInput, _mapId);
        SetText(_nameInput, _doc.Name);
        SetStatus($"Loaded {Path.GetFileName(path)} ({Objects().Count()} objects).");
        return true;
    }

    /// <summary>Edits another map from now on.</summary>
    private void Open(MapDocument doc, string id)
    {
        (_doc, _mapId) = (doc, id);
        _ghost.Forget();
        _ruler.Clear();
        _telescopic.Reset();
        _lastBreadcrumb = string.Empty;
        ResetUndoHistory();
    }

    public void NewMap()
    {
        _levels.Clear();
        Open(new MapDocument(), NewMapId);
        SetMapName("New Map");
        var floor = AddEntity("MapBrush", new Vector3(0, -0.25f, 0), "floor");
        Proto.Edit(floor, (ref MapBrushComponent b) => { b.Size = new Vector3(30, 0.5f, 14); b.Color = MapEditorProperties.Palette[0].Color; });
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

    /// <summary>A new entity standing somewhere, on the grid unless the ground is askew there.</summary>
    public MapEntity AddAt(string proto, string name, in SpawnSpot spot, float lift = 0f, Vector3 turn = default)
    {
        bool level = spot.Turn.IsIdentity || spot.Up.Y > 0.99999f;
        var at = spot.At.ToFloat();
        if (level) at = Snap(at) with { Y = at.Y };
        var e = AddEntity(proto, at + spot.Up * lift, UniqueName(name));
        if (!level) Proto.SetEuler(e, QuaternionExtensions.ToEulerZYX(Quaternion.Normalize(spot.Turn * MapMath.Euler(turn))) * (180f / MathF.PI));
        else if (turn != default) Proto.SetEuler(e, turn);
        return e;
    }

    internal void SetName(MapEntity e, string name)
    {
        if (name.Length > 0) e.SetOverride("MapName", "name", name);
        else e.RemoveOverride("MapName", "name", dropEmpty: true);
    }

    internal static string NameOf(MapEntity e) => e.GetOverride("MapName", "name") as string ?? string.Empty;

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
            int left = _ghost.Carried;
            SetStatus($"Saved {path}" + (left > 0 ? $" {left} {(left == 1 ? "thing" : "things")} in your hands or bag {(left == 1 ? "was" : "were")} left out." : string.Empty));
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
        if (_drops != null && _drops.TryHandle(action, widget, text)) return;
        if (_table != null && _table.Owns(action))
        {
            // The property table: every property of the selection listed, picked from a list or typed into.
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

            case "map:add-prop": _target.Put("Light", new SpawnSpot(Snap(PlacementPoint() with { Y = 3 }).ToDouble(), Quaternion.Identity), out _); break;
            case var add when add.StartsWith("map:add-", StringComparison.Ordinal):
                if (Proto.EnumeratePrototypes<SpawnPartPrototype>().FirstOrDefault(p => p.ID.Equals(add["map:add-".Length..], StringComparison.OrdinalIgnoreCase)) is { } part)
                    _target.Put(part, new SpawnSpot(Snap(PlacementPoint()).ToDouble(), Quaternion.Identity), out _);
                break;
            case "map:spawn": _spawn.Toggle(); break;

            case "map:sel-prev":
            case "map:sel-next":
                CycleSelection(dir);
                break;
            case "map:duplicate": Duplicate(); break;
            case "map:delete": Delete(); break;
            case "map:focus": FocusSelection(); break;

            case "map:grid": _gridIndex = (_gridIndex + 1) % Rules.Grids.Length; break;
            case "map:grid-back": _gridIndex = (_gridIndex + Rules.Grids.Length - 1) % Rules.Grids.Length; break;

            case "map:hands":
                _ghost.Grabbing = !_ghost.Grabbing;
                if (_root.IsAlive()) _root.Get<UiScreenComponent>().Modal = !_ghost.Grabbing; // with hands the game's own keys work too
                SetStatus(_ghost.Grabbing ? "The hands grab: click a loose thing to take it, click a place to put it down, B for the bag." : "The hands only show. A click selects.");
                break;
            case "map:fly": Free(!_looking); break;
            case "map:ruler":
                _ruler.Toggle();
                SetStatus(_ruler.On ? "Ruler: click two places." : "Ruler put away.");
                break;
            case "map:time":
                _timeIndex = (_timeIndex + 1) % Rules.TimeSpeeds.Length;
                _sky.Speed(Rules.TimeSpeeds[_timeIndex]);
                break;
            case "map:undo": Undo(); break;
            case "map:redo": Redo(); break;
            case "map:gizmo-space":
                Gizmo.Local = !Gizmo.Local;
                if (_gizmoSpaceButton.IsAlive() && _gizmoSpaceButton.Has<WidgetTextComponent>())
                    _gizmoSpaceButton.Get<WidgetTextComponent>().Text = Gizmo.Local ? "Local (X)" : "World (X)";
                SetStatus(Gizmo.Local ? "Gizmo space: Local" : "Gizmo space: World");
                break;
            case "map:view-system": Look(_sky.System(), "The solar system."); break;
            case "map:view-planet": Look(_sky.Planet(), "The planet the map is on."); break;
            case "map:view-level": if (SelectedBody != null) Select(0); Look((Vector3D<double>.Zero, 28f), "The map."); break;
            case "map:into": Into(); break;
            case "map:out": Out(); break;
            case "map:close":
                if (_ghost.Carried is > 0 and var carried && !_bagWarned)
                {
                    _bagWarned = true;
                    SetStatus($"{carried} {(carried == 1 ? "thing is" : "things are")} in your hands or bag and will be gone. Put them down, or press again to leave.");
                    break;
                }
                UiRequests.ShowScreen(Core.World, "EditorSelector");
                break;
        }
    }

    /// <summary>A lane end with Auto resolved against the document's zones (what the game will do there).</summary>
    internal LaneEndMode ResolvedEnd(MapEntity lane, int side)
    {
        var zones = Objects().Where(o => KindOf(o) == MapObjectKind.Zone)
            .Select(z => (PositionOf(z), MapMath.Euler(Proto.GetEuler(z)), Proto.Get<FreeRoamZoneComponent>(z).HalfExtents)).ToList();
        return LaneMath.ResolveEnd(Proto.Get<LaneTrackComponent>(lane), PositionOf(lane), MapMath.Euler(Proto.GetEuler(lane)), side, zones);
    }

    internal string EndLabel(MapEntity lane, int side)
    {
        var m = Proto.Get<LaneTrackComponent>(lane).End(side);
        return m == LaneEndMode.Auto ? $"Auto ({ResolvedEnd(lane, side)})" : m.ToString();
    }

    private string UniqueName(string prefix)
    {
        var set = new HashSet<string>(_doc.Entities.Select(NameOf), StringComparer.OrdinalIgnoreCase);
        for (int i = 1; ; i++) if (!set.Contains(prefix + i)) return prefix + i;
    }

    internal void Added(MapEntity e)
    {
        Select(e.Uid);
        Edited();
        SetStatus($"Added {Describe(e.Uid)}.");
    }

    private void Edited()
    {
        if (!_dragging && !Gizmo.Dragging)
            CommitUndoSnapshot();
        else
            _snapshotPending = true;
        _unsaved = true;
        _worldDirty = true;
        _uiDirty = true;
    }

    private void ResetUndoHistory()
    {
        _undo.Clear();
        _redo.Clear();
        _lastSnapshot = MapSerializer.Write(_doc);
        _snapshotPending = false;
    }

    private void CommitUndoSnapshot()
    {
        string now = MapSerializer.Write(_doc);
        if (string.Equals(now, _lastSnapshot, StringComparison.Ordinal)) return;
        if (!string.IsNullOrEmpty(_lastSnapshot))
        {
            _undo.Push(_lastSnapshot);
            if (_undo.Count > MaxUndoSteps)
            {
                var keep = _undo.Take(MaxUndoSteps).Reverse().ToArray();
                _undo.Clear();
                foreach (var s in keep) _undo.Push(s);
            }
        }
        _redo.Clear();
        _lastSnapshot = now;
        _snapshotPending = false;
    }

    private void Undo()
    {
        if (_undo.Count == 0) { SetStatus("Nothing to undo."); return; }
        string current = MapSerializer.Write(_doc);
        _redo.Push(current);
        string prev = _undo.Pop();
        _doc = MapSerializer.Parse(prev);
        _lastSnapshot = prev;
        _unsaved = true;
        _worldDirty = true;
        _uiDirty = true;
        Select(_doc.Find(_selUid) != null ? _selUid : 0);
        SetStatus($"Undo ({_undo.Count} left).");
    }

    private void Redo()
    {
        if (_redo.Count == 0) { SetStatus("Nothing to redo."); return; }
        string current = MapSerializer.Write(_doc);
        _undo.Push(current);
        string next = _redo.Pop();
        _doc = MapSerializer.Parse(next);
        _lastSnapshot = next;
        _unsaved = true;
        _worldDirty = true;
        _uiDirty = true;
        Select(_doc.Find(_selUid) != null ? _selUid : 0);
        SetStatus($"Redo ({_redo.Count} left).");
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
        if (Proto.Has<LevelStampComponent>(e)) return MapObjectKind.Stamp;
        return MapObjectKind.Prop;
    }

    /// <summary>The selectable entities, by kind then uid (the Tab order).</summary>
    private IEnumerable<MapEntity> Objects() => _doc.Entities.Where(e => KindOf(e) != null).OrderBy(e => KindOf(e)).ThenBy(e => e.Uid);

    internal MapEntity? Selected => _selUid == 0 ? null : _doc.Find(_selUid);

    public void Select(int uid)
    {
        var e = uid == 0 ? null : _doc.Find(uid);
        if (e == null || KindOf(e) == null) { e = null; uid = 0; }
        bool changed = uid != _selUid || SelectedBody != null;
        SelectedBody = null;
        _followBody = null;
        _selUid = uid;
        _selKind = e == null ? null : KindOf(e);
        if (changed) _propIndex = 0;
        BuildProps();
        _uiDirty = true;
    }

    public void SelectBody(string id)
    {
        Select(0);
        SelectedBody = id;
        _propIndex = 0;
        _dragging = false;
        BuildProps();
        SetStatus($"{id}   F to follow   Tab cycles bodies   initial state at map start");
    }

    private void CycleSelection(int dir)
    {
        if (ShowOrbits && _sky.Cycle(SelectedBody, dir) is { } id)
        {
            SelectBody(id);
            return;
        }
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

    private void FocusSelection()
    {
        if (SelectedBody is { } id && _sky.Frame(id) is { } body)
        {
            Look(body, $"Following {id}.");
            _followBody = body.Focus;
            return;
        }
        if (Selected is not { } e) { _view.FocusOffset = Vector3.Zero; return; }
        if (_selKind == MapObjectKind.Stamp && _stamps.TryWhere(e, out var at, out _, out var hull))
        {
            _view.PreciseFocus = at;
            _view.Distance = MathF.Max(4f, hull.Half.Length() * 2.8f);
            return;
        }
        var transform = Proto.Get<TransformComponent>(e);
        _view.PreciseFocus = transform.Position;
        float radius = _selKind switch
        {
            MapObjectKind.Brush => Proto.Get<MapBrushComponent>(e).Size.Length() * 0.5f,
            MapObjectKind.Zone => Proto.Get<FreeRoamZoneComponent>(e).HalfExtents.Length(),
            MapObjectKind.Lane => Proto.Get<LaneTrackComponent>(e).HalfLength,
            _ => transform.Scale.Length() * 0.5f
        };
        _view.Distance = Math.Clamp(radius * 2.8f, 4f, _view.MaxDistance);
    }

    /// <summary>Goes into the selected stamp: its level is edited, and every stamp of it changes.</summary>
    private void Into()
    {
        if (Selected is not { } e || _selKind != MapObjectKind.Stamp) { SetStatus("Select a stamped level first."); return; }
        string level = Proto.Get<LevelStampComponent>(e).Level;
        int uses = _stamps.Uses(_doc, level);
        var from = new MapEditorLevels.Place(_doc, _mapId, _unsaved, _selUid, _view.PreciseFocus, _view.Distance);
        if (_levels.Holds(level) || level.Equals(_mapId, StringComparison.OrdinalIgnoreCase)) { SetStatus("That level is open already."); return; }
        if (!Read(level)) return;
        _levels.Push(from);
        (_view.FocusOffset, _view.Distance) = (Vector3.Zero, 28f);
        SetStatus($"Editing {level} itself. It is stamped {uses} {(uses == 1 ? "time" : "times")} in {from.MapId}. Escape goes back.");
    }

    /// <summary>Back to the map the level is stamped into. False when this is the outermost.</summary>
    private bool Out()
    {
        if (!_levels.Any) return false;
        if (_unsaved && !_levels.Warned)
        {
            _levels.Warned = true;
            SetStatus($"{_mapId} has changes. Save it (Ctrl+S), or go back again to drop them.");
            return true;
        }
        var to = _levels.Pop();
        Open(to.Doc, to.MapId);
        (_unsaved, _view.PreciseFocus, _view.Distance) = (to.Unsaved, to.Focus, to.Distance);
        Select(to.Selected);
        _worldDirty = _uiDirty = true;
        SetText(_idInput, _mapId);
        SetText(_nameInput, _doc.Name);
        SetStatus($"Back in {_mapId}.");
        return true;
    }

    private void Look((Vector3D<double> Focus, float Distance)? at, string said)
    {
        if (at is not { } view) { SetStatus("This map isn't on a planet of a solar system."); return; }
        _followBody = null;
        _view.MaxDistance = MathF.Max(_view.MaxDistance, view.Distance * 2f);
        (_view.PreciseFocus, _view.Distance) = (view.Focus, Math.Clamp(view.Distance, 0.3f, _view.MaxDistance));
        SetStatus(said);
    }

    internal Vector3 PositionOf(MapEntity e) => Proto.Has<LevelStampComponent>(e) && _stamps.TryWhere(e, out var at, out _, out _)
        ? at.ToFloat() : Proto.Get<TransformComponent>(e).Position.ToFloat();

    internal void SetPosition(MapEntity e, Vector3 p)
    {
        if (Proto.Has<LevelStampComponent>(e)) _stamps.Move(e, p.ToDouble());
        else PutAt(e, p);
    }

    private void PutAt(MapEntity e, Vector3 p) => Proto.Edit(e, (ref TransformComponent t) => t.Position = p.ToDouble());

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
        if (_selKind == MapObjectKind.Stamp) { _stamps.Turn(e, degrees); Edited(); return; }
        var r = Proto.GetEuler(e);
        Proto.SetEuler(e, r with { Y = Wrap(r.Y + degrees) });
        Edited();
    }

    internal static float Wrap(float deg)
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
            MapObjectKind.Stamp => EditorStampSystem.Describe(Proto.Get<LevelStampComponent>(e)) + (_stamps.Refused(e) ? " (can't be placed)" : string.Empty),
            _ => $"prop {name} ({e.Proto})"
        };
    }

    /// <summary>Picks the object under the mouse: boxes by ray, everything else by on-screen distance to its marker.</summary>
    public bool Pick(Vector3D<double> rayOrigin, Vector3 rayDir, Vector2 mouse, out int uid)
    {
        uid = 0;
        float best = float.MaxValue;
        // Markers first: they sit on top of the floor boxes and are small, so they win within 16 px.
        float bestPx = 16f;
        foreach (var e in Objects())
        {
            if (KindOf(e) is MapObjectKind.Brush or MapObjectKind.Stamp) continue;
            if (!EditorViewport.TryProject(Proto.Get<TransformComponent>(e).Position, out Vector2 screen)) continue;
            float px = Vector2.Distance(screen, mouse);
            if (px < bestPx) { bestPx = px; uid = e.Uid; }
        }
        if (uid != 0) return true;

        foreach (var e in Objects())
        {
            if (KindOf(e) != MapObjectKind.Brush) continue;
            var size = Proto.Get<MapBrushComponent>(e).Size;
            if (MapMath.RayBox((rayOrigin - Proto.Get<TransformComponent>(e).Position).ToFloat(), rayDir, Vector3.Zero, MapMath.Euler(Proto.GetEuler(e)), size * 0.5f, MathF.Max(Rules.Reach, _view.Distance * 8f), out float d, out _) && d < best)
            {
                best = d;
                uid = e.Uid;
            }
        }
        // A stamped level is one thing, whatever of it is clicked. A box of the map in front of it comes first.
        if (_stamps.Pick(Objects().Where(e => KindOf(e) == MapObjectKind.Stamp), rayOrigin, rayDir, MathF.Max(Rules.Reach, _view.Distance * 8f), out float far) is { } stamp && far < best) uid = stamp.Uid;
        return uid != 0;
    }

    // =====================================================================================================
    // Viewport input
    // =====================================================================================================

    /// <summary>The ghost flies with the movement keys, faster the further out the view is.</summary>
    private void Fly(float deltaTime)
    {
        bool typing = Input.IsKeyboardCapturedByUi;
        if (!typing && Input.IsKeyPressedRaw(Key.V)) Handle("map:fly");
        // Alt lends the mouse back while it is held.
        bool alt = Input.IsKeyDownRaw(Key.AltLeft) || Input.IsKeyDownRaw(Key.AltRight);
        var mode = _looking && !alt && !_spawn.IsOpen ? EngineCursorMode.Raw : EngineCursorMode.Normal;
        if (Input.CursorMode != mode) Input.SetCursorMode(mode);
        else if (mode == EngineCursorMode.Raw) _view.Look(Input.MouseDelta);

        _view.Upright = _surface.Upright(_view.Focus);
        bool ctrl = Input.IsKeyDownRaw(Key.ControlLeft) || Input.IsKeyDownRaw(Key.ControlRight);
        if (typing) return;
        _view.Basis(out Vector3 forward, out Vector3 right, out _);
        Vector3 up = Vector3.Transform(Vector3.UnitY, _view.Upright), way = Vector3.Zero;
        bool letters = false;
        void Key_(Key key, Vector3 to) { if (!Input.IsKeyDownRaw(key)) return; letters = true; if (!ctrl) way += to; }
        Key_(Key.W, forward); Key_(Key.S, -forward); Key_(Key.D, right); Key_(Key.A, -right);
        if (Input.IsKeyDownRaw(Key.Space)) way += up;
        if (ctrl && !letters) way -= up; // Ctrl with a letter is a shortcut
        if (way.LengthSquared() < 1e-6f) return;
        bool fast = Input.IsKeyDownRaw(Key.ShiftLeft) || Input.IsKeyDownRaw(Key.ShiftRight);
        _view.Fly(Vector3.Normalize(way) * MathF.Max(Rules.SlowestFlight, _view.Distance * Rules.FlySpeed) * (fast ? Rules.FastFlight : 1f) * deltaTime);
    }

    /// <summary>Looks around with the mouse, or gives it back.</summary>
    private void Free(bool looking)
    {
        _looking = looking;
        if (!looking && Input.CursorMode == EngineCursorMode.Raw) Input.SetCursorMode(EngineCursorMode.Normal);
    }

    private void FollowGhost()
    {
        if (!SkeletonHierarchy.IsAlive(_view.Camera)) return;
        var view = _view.Camera.Get<TransformComponent>();
        (Vector3D<double>, Quaternion)? tool = null;
        if (_spawn.Placing && _spawn.Spot is { } spot) tool = (spot.At, spot.Turn);
        else if (Gizmo.Dragging && TryGizmoTarget(out var at, out var turn, out _)) tool = (at.ToDouble(), turn);
        else if (_dragging) tool = (PositionOf(_selUid).ToDouble(), view.Rotation);
        _ghost.Follow(view, tool);
    }

    /// <summary>The hands took something out of the map, or put something into it.</summary>
    private void TakenOrPut()
    {
        if (_doc.Find(_selUid) == null) Select(0);
        (_unsaved, _uiDirty, _bagWarned) = (true, true, false);
    }

    private void HandleViewportInput()
    {
        if (_drops.IsOpen) return; // the list has the keyboard, and Escape closes it
        // The spawn menu has the mouse while it is open or something is being put down.
        if (_spawn.IsOpen || _spawn.Placing || _spawn.Took) return;
        if (!Input.IsKeyboardCapturedByUi && Input.IsKeyPressedRaw(Key.Escape))
        {
            if (_ruler.On) Handle("map:ruler");
            else if (_looking) Free(false);
            else if (!Out()) Handle("map:close");
            return;
        }
        bool keys = !Input.IsKeyboardCapturedByUi;
        bool ctrl = Input.IsKeyDownRaw(Key.ControlLeft) || Input.IsKeyDownRaw(Key.ControlRight);
        bool shift = Input.IsKeyDownRaw(Key.ShiftLeft) || Input.IsKeyDownRaw(Key.ShiftRight);

        if (keys)
        {
            if (ctrl && shift && Input.IsKeyPressedRaw(Key.Z)) Handle("map:redo");
            else if (ctrl && Input.IsKeyPressedRaw(Key.Z)) Handle("map:undo");
            else if (ctrl && Input.IsKeyPressedRaw(Key.Y)) Handle("map:redo");
            else if (ctrl && Input.IsKeyPressedRaw(Key.S)) Handle("map:save");
            else if (ctrl && Input.IsKeyPressedRaw(Key.D)) Handle("map:duplicate");
            else if (Input.IsKeyPressedRaw(Key.X)) Handle("map:gizmo-space");
            else if (Input.IsKeyPressedRaw(Key.Delete)) Handle("map:delete");
            else if (Input.IsKeyPressedRaw(Key.F)) Handle("map:focus");
            else if (Input.IsKeyPressedRaw(Key.G)) Handle(shift ? "map:grid-back" : "map:grid");
            else if (Input.IsKeyPressedRaw(Key.Tab)) Handle(shift ? "map:sel-prev" : "map:sel-next");
            else if (Input.IsKeyPressedRaw(Key.LeftBracket)) Rotate(shift ? -90f : -15f);
            else if (Input.IsKeyPressedRaw(Key.RightBracket)) Rotate(shift ? 90f : 15f);
            else if (Input.IsKeyRepeatingRaw(Key.Comma))
            {
                double hrs = shift ? -24.0 : -1.0;
                if (_sky.ScrubEpochHours(hrs)) SetStatus($"Epoch scrubbed {hrs:+0;-0} h (orbits frozen).");
            }
            else if (Input.IsKeyRepeatingRaw(Key.Period))
            {
                double hrs = shift ? 24.0 : 1.0;
                if (_sky.ScrubEpochHours(hrs)) SetStatus($"Epoch scrubbed {hrs:+0;-0} h (orbits frozen).");
            }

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

        if (Input.IsMouseCapturedByUi && !_dragging && !Gizmo.Dragging || Input.CursorMode == EngineCursorMode.Raw) return;

        if (_ruler.On)
        {
            if (!Input.IsMouseButtonPressed(MouseButton.Left) || !_surface.TryMouse(0.0, out var spot)) return;
            _ruler.Click(spot.At);
            if (_ruler.Length is { } length) SetStatus($"{StampForm.Metres(length)} ({length.ToString("0.###", CultureInfo.InvariantCulture)} m)");
            return;
        }

        // The selected brush or prop gets a move / rotate / scale gizmo; its handles win over picking and plane drags.
        if (!_dragging && UpdateGizmo()) return;

        if (Input.IsMouseButtonPressed(MouseButton.Left) && EditorViewport.TryMouseRay(out var origin, out var dir))
        {
            bool alt = Input.IsKeyDownRaw(Key.AltLeft) || Input.IsKeyDownRaw(Key.AltRight); // then the game itself lets the hands click
            if (!alt && _ghost.Click(origin, dir) || alt && _ghost.Grabbing) return;
            bool twice = _sinceClick.Elapsed.TotalSeconds < Rules.DoubleClick;
            _sinceClick.Restart();
            // Stamp handles and geometry take priority over the planet behind them.
            MapEntity? stamp = null;
            if (!alt && ShowOrbits)
            {
                var stamps = Objects().Where(e => KindOf(e) == MapObjectKind.Stamp);
                stamp = _stamps.PickMarker(stamps, EyePosition, Input.MousePosition)
                    ?? _stamps.Pick(stamps, origin, dir, _view.Distance * 8f, out _);
                if (stamp != null && _stamps.TryWhere(stamp, out var at, out _, out _) &&
                    !_stamps.Visible(stamp, EyePosition, at)) stamp = null;
            }
            if (stamp == null && !alt && ShowOrbits &&
                _sky.Pick(origin, dir, Input.MousePosition) is { } body)
            {
                bool frame = twice && SelectedBody == body;
                SelectBody(body);
                if (frame) FocusSelection();
                return;
            }
            int uid = stamp?.Uid ?? 0;
            if (stamp != null || Pick(origin, dir, Input.MousePosition, out uid))
            {
                if (twice && uid == _selUid && _selKind == MapObjectKind.Stamp) { Into(); return; }
                Select(uid);
                _surfaceDrag = stamp != null && Proto.Get<LevelStampComponent>(stamp).On.Length > 0;
                if (_surfaceDrag)
                {
                    _stampDown = Input.MousePosition;
                    _dragging = true;
                    SetStatus($"Drag {Describe(uid)} over its planet. Height stays fixed.");
                    return;
                }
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
            if (_surfaceDrag && Selected is { } level)
            {
                if (Vector2.DistanceSquared(Input.MousePosition, _stampDown) > 4f &&
                    EditorViewport.TryMouseRay(out var eye, out var ray) && _stamps.DragSurface(level, eye, ray))
                {
                    _stampDown = Input.MousePosition;
                    Edited();
                }
                return;
            }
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

    internal Vector3D<double> EyePosition => SkeletonHierarchy.IsAlive(_view.Camera)
        ? _view.Camera.Get<TransformComponent>().Position : _view.Focus;

    /// <summary>The selected object's transform for the gizmo (brushes, props and stamped levels).</summary>
    public bool TryGizmoTarget(out Vector3 position, out Quaternion rotation, out Vector3 scale)
    {
        position = default; rotation = Quaternion.Identity; scale = Vector3.One;
        if (Selected is { } stamp && _selKind == MapObjectKind.Stamp)
        {
            if (!_stamps.TryWhere(stamp, out var at, out rotation, out _)) return false;
            position = at.ToFloat();
            return true;
        }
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
        if (Selected is { } stamp && _selKind == MapObjectKind.Stamp)
        {
            _stamps.Move(stamp, position.ToDouble());
            if (_stamps.TryWhere(stamp, out _, out var was, out _))
            {
                // Only what it turned round its own up: how it leans is typed.
                var turned = Quaternion.Normalize(Quaternion.Conjugate(was) * rotation);
                float yaw = 2f * MathF.Atan2(turned.Y, turned.W) * 180f / MathF.PI;
                if (MathF.Abs(yaw) > 0.01f) _stamps.Turn(stamp, yaw);
            }
            Edited();
            return;
        }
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
        Gizmo.ShowScale = _selKind != MapObjectKind.Stamp;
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
        // A level that is being dragged is put down once: until then its outline goes along.
        bool drags = _dragging || Gizmo.Dragging;
        bool Waits(MapEntity e) => drags && e.Uid == _selUid && Proto.Has<LevelStampComponent>(e);
        _worldDirty = Selected is { } held && Waits(held);
        if (_patch.Show(_doc, _mapId, Waits))
        {
            _sky.Speed(Rules.TimeSpeeds[_timeIndex]);
            _view.MaxDistance = MathF.Max(Rules.MaxDistance, (_sky.System()?.Distance ?? 0f) * 2f);
        }
    }

    // =====================================================================================================
    // Properties
    // =====================================================================================================

    private void BuildProps()
    {
        _rows.Build(Selected, _selKind);
        if (SelectedBody is { } id && _doc.Settings is { } settings)
            _rows.BuildOrbit(settings, id);
        _propIndex = Math.Clamp(_propIndex, 0, Math.Max(0, _props.Count - 1));
    }

    /// <summary>Sets a property of the selection by name, as typing or picking it does (tests, console).</summary>
    public bool SetProperty(string name, string value)
    {
        int at = _props.ToList().FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return false;
        if (!PropertyTable.Apply(_props[at], value)) return false;
        Edited();
        BuildProps();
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
        SetText(_selLabel, SelectedBody is { } id ? $"{id} (initial orbit)" : _selKind == null ? "Nothing selected (click an object)" : Describe(_selUid));
        SetText(_gridLabel, GridText(Grid) + " (G)");
        SetText(_timeButton, TimeText(Rules.TimeSpeeds[_timeIndex]));
        SetText(_handsButton, _ghost.Grabbing ? "Hands grab: on" : "Hands grab: off");
        SetText(_flyButton, _looking ? "Look: Alt for mouse" : "Look around (V)");
        string tele = _telescopic.Breadcrumb;
        string levelChain = string.Join(" > ", _levels.Names.Append(_mapId));
        SetText(_whereLabel, string.IsNullOrEmpty(tele) || tele == "Local Origin"
            ? string.Join(" > ", _sky.Names().Concat(_levels.Names).Append(_mapId))
            : $"{tele}  |  {levelChain}");
        var counts = Objects().GroupBy(e => KindOf(e)!.Value).ToDictionary(k => k.Key, k => k.Count());
        int Count(MapObjectKind kind) => counts.GetValueOrDefault(kind);
        SetText(_countLabel, $"{_mapId}{(_unsaved ? " *" : string.Empty)}: {Count(MapObjectKind.Brush)} boxes, {Count(MapObjectKind.Lane)} lanes, {Count(MapObjectKind.Zone)} zones, {Count(MapObjectKind.Spawn)} spawns, {Count(MapObjectKind.Prop)} props, {Count(MapObjectKind.Stamp)} levels");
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
