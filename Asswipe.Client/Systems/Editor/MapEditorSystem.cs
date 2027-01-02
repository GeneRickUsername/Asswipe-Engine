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
public enum MapObjectKind : byte { Brush = 0, Lane, Zone, Spawn, Prop, Stamp, Settlement }

/// <summary>Interactive viewport click-to-place modes for planets and orbits.</summary>
public enum MapPlaceTool : byte { None = 0, SurfaceStamp, OrbitStamp, PlanetSpawn, DrawRoad }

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
/// Over a planet the view goes along the ground (<see cref="MapGlobeCamera"/>): the wheel heads for what is under the mouse, dragging bare ground
/// pulls it along, a double click flies there, Home turns north up, Backspace goes back to the last view, and P lists every place.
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
    [Dependency] private Asswipe.Shared.Systems.Ground.GroundSystem _ground = default!;
    [Dependency] private Asswipe.Client.Systems.Maps.SettlementSystem _settlements = default!;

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
    internal MapEditorRulesPrototype Rules => _surface.Rules;
    internal SolarBodySystem Bodies => _bodies;
    private PropertyTable? _table;
    private Entity _propTable = Entity.Null;

    private EditorViewport _view = null!;
    private MapGlobeCamera _globe = null!;
    private MapEditorNames _names = null!;
    private MapPlaces _places = null!;
    /// <summary>How each map was last looked at.</summary>
    private readonly Dictionary<string, MapGlobeCamera.Look> _leftAt = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>A map was just opened, and the view has yet to go where it was left, or to where players start.</summary>
    private bool _arriving;
    /// <summary>The ground was pressed on: where, what body it is, and whether it was the second click.</summary>
    private (Vector2 Down, string? Body, bool Twice, bool Moved)? _pressed;
    private Vector3D<double>? _townHeld;
    private MapPlaceAim _aim = null!;
    /// <summary>The point of a town's roads that is dragged.</summary>
    private int? _nodeHeld;
    /// <summary>Something that stands on the ground is dragged: how far east and south of the mouse it is, how high over the ground, and how it was turned where it began.</summary>
    private (Vector2D<double> Off, double Over, Quaternion Turned, Vector3 From)? _slid;
    private Entity _root = Entity.Null, _overlay = Entity.Null;
    private Entity _status, _mapLabel, _idInput, _nameInput, _selLabel, _bodyLabel, _templateLabel, _gridLabel, _countLabel, _timeButton, _handsButton, _flyButton, _whereLabel, _gizmoSpaceButton, _orbitsButton;
    private Entity _groundViewButton, _siteSizeButton, _siteSlopeButton, _siteCoastButton;
    private Entity _stampActionsPanel, _spawnActionsPanel, _settlementActionsPanel, _houseActionsPanel, _placeSurfaceBtn, _placeOrbitBtn, _placeSpawnBtn, _placeRoadBtn;
    /// <summary>A step of undo: the map, and how the houses of its towns are built.</summary>
    private readonly record struct Snapshot(string Map, System.Collections.Immutable.ImmutableSortedDictionary<string, string> Houses);

    private readonly Stack<Snapshot> _undo = new();
    private readonly Stack<Snapshot> _redo = new();
    private Snapshot _lastSnapshot;
    private bool _snapshotPending;
    private const int MaxUndoSteps = 50;
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    private MapDocument _doc = new();
    private string _mapId = NewMapId;
    private EditorDropdowns _drops = null!;
    private readonly List<int> _listed = new();
    private readonly List<string> _bodyChoices = new();
    private List<string> _stampTemplates = new();
    private string _stampTemplate = "Station";
    private List<MapFiles.Entry> _files = new();
    private int _fileIndex;
    private MapObjectKind? _selKind;
    public string? SelectedBody { get; private set; }
    public bool ShowAllOrbits { get; private set; } = true;
    public MapPlaceTool ActivePlaceTool { get; private set; }
    public string StampTemplate => _stampTemplate;
    internal bool ShowOrbits => _view.Distance > MapEditorOverlay.SkyFrom || SelectedBody != null
        || (ShowAllOrbits && _view.Distance > 250f && _bodies.TrySky(out _, out _, out _));
    private Vector3D<double>? _followBody;
    private int _selUid;
    private IReadOnlyList<PropertyTable.Row> _props => Houses.Open ? Houses.Rows : _rows.Rows;

    private MapHouses? _houses;
    /// <summary>Edits how the houses of towns are built.</summary>
    public MapHouses Houses => _houses ??= new MapHouses(Proto, _settlements.DesignChanged) { Stands = () => TryPickedLot(out _) };
    private int _propIndex;
    private int _gridIndex = 2;
    private bool _worldDirty = true;
    private bool _uiDirty = true;
    private bool _unsaved;
    private string _statusText = string.Empty;
    private bool _dragging;
    private bool _surfaceDrag;
    private bool _spawnSurfaceDrag;
    private bool _velHandleHover;
    private bool _velHandleDrag;
    private Vector3D<double> _velDragPlaneOrigin;
    private Vector3 _velDragPlaneNormal;
    private double _velDragScale;
    private Vector2 _stampDown;
    private bool _handedOff;
    private Vector3 _dragOffset;
    private float _dragPlane;
    private bool _looking, _bagWarned;
    private int _timeIndex;
    private readonly MapRuler _ruler = new();
    private readonly Stopwatch _sinceClick = Stopwatch.StartNew();

    // Interactive placement preview state
    private float _placeHeading;
    private double _placeHeight;
    private double _placeOrbitAlt;
    private double _placeInclination;
    private bool _placePreviewValid;
    private bool _placePreviewClear;
    private string _placePreviewError = string.Empty;
    private LevelStampComponent _placeStampSpec;
    private SpawnPointComponent _placeSpawnSpec;
    private Vector3D<double> _placePreviewAt;
    private Quaternion _placePreviewTurn = Quaternion.Identity;
    private Asswipe.Shared.Data.Space.ShipHull _placePreviewHull;
    private readonly List<Vector3D<double>> _placePreviewPath = new();
    private Vector3D<double> _placePreviewPeri, _placePreviewApo, _placePreviewVelWorld;
    private int _roadLastNodeId = -1;
    private string _selectedLotKey = string.Empty;
    private string _selectedLotBuilding = string.Empty;
    private bool _selectedLotAnchored;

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
    public MapGlobeCamera GlobeView => _globe;
    public MapEditorNames Names => _names;
    public MapWorkArea Work { get; private set; } = null!;
    public MapGroundView GroundView { get; private set; } = null!;
    public MapSites Sites { get; private set; } = null!;

    /// <summary>The viewport overlay pen (line/point stats for tests).</summary>
    public OverlayPen OverlayPen => _view.Pen;

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, Vector3D<double>.Zero, "EditorOverlayDot") { MaxDistance = Rules.MaxDistance };
        _rows = new MapEditorProperties(this, Proto, Core.SystemRegistry.GetSystem<SolarBodySystem>());
        _painter = new MapEditorOverlay(this, Proto, _view, _stamps);
        _target = new MapSpawnTarget(this, Proto, _levelStamps);
        _globe = new MapGlobeCamera(_view, _bodies, _ground, _rails, () => Rules);
        _names = new MapEditorNames(this, Proto);
        _places = new MapPlaces(this);
        Work = new MapWorkArea(() => Rules);
        GroundView = new MapGroundView(() => Rules);
        Sites = new MapSites(this);
        _aim = new MapPlaceAim(_globe, () => Rules);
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
        if (_arriving && !_worldDirty) Arrive();
        _globe.Sync(at => _surface.Upright(at));
        Fly(deltaTime);
        _globe.Update(deltaTime);
        bool blockCamMouse = Gizmo.Dragging || _velHandleDrag || _looking || _drops.IsOpen
            || (ActivePlaceTool != MapPlaceTool.None && !(_aim.Far && ActivePlaceTool != MapPlaceTool.OrbitStamp) && MathF.Abs(Input.ScrollDelta.Y) > 0.0001f);
        _globe.Mouse(blockCamMouse);
        _view.UpdateCamera(blockMouse: blockCamMouse || _globe.Over);
        if (_telescopic.Update(_bodies, _rails, EyePosition, _view.Focus, _view.Distance, out string? switchedTo))
        {
            _uiDirty = true;
            if (switchedTo != null)
                SetStatus($"Origin -> {switchedTo}");
            else
                SetStatus("Origin -> System");
        }
        if (_telescopic.Breadcrumb != _lastBreadcrumb)
        {
            _lastBreadcrumb = _telescopic.Breadcrumb;
            _uiDirty = true;
        }
        if (_spawn.IsOpen || _spawn.Placing) ActivePlaceTool = MapPlaceTool.None;
        Work.Sync(_globe, _view, _dragging || Gizmo.Dragging);
        HandleViewportInput();
        if (_snapshotPending && !_dragging && !Gizmo.Dragging && !_velHandleDrag) CommitUndoSnapshot();
        if (_handedOff || _root == Entity.Null) return;
        if (_ghost.Track(_doc, Rules.SettleSeconds, deltaTime)) TakenOrPut();
        if (_worldDirty) Rebuild();
        FollowGhost();
        _painter.Draw(_overlay, Objects(), _selUid, _ruler);
        _names.Draw(_globe, NamedPlaces());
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
        Houses.Start();
        _overlay = Proto.FindWidget(root, "Overlay");
        _status = Proto.FindWidget(root, "StatusLabel");
        _mapLabel = Proto.FindWidget(root, "MapLabel");
        _drops = new EditorDropdowns(Proto, _interaction, "map");
        _drops.Add("files", "MapLabel", ListFiles, () => _fileIndex, i => { _fileIndex = i; if (i >= 0 && i < _files.Count) LoadFile(_files[i].Id); _uiDirty = true; });
        _drops.Add("body", "BodyLabel", ListBodies, () => _bodyChoices.IndexOf(ActiveBodyForTools() ?? "System"), PickBodyFromDropdown);
        _drops.Add("sel", "SelectionLabel", ListObjects, () => _listed.IndexOf(_selUid), i => Select(_listed[i]));
        _drops.Add("template", "StampTemplateLabel", ListStampTemplates, () => _stampTemplates.IndexOf(_stampTemplate), i => { if (i >= 0 && i < _stampTemplates.Count) { _stampTemplate = _stampTemplates[i]; _uiDirty = true; } });
        var places = _drops.Add("places", "PlacesButton", _places.List, () => -1, _places.Pick);
        (places.Typed, places.Nothing) = (_places.Typed, MapPlaces.Hint);
        _drops.Add("ground", "GroundViewButton", () => MapGroundView.Names, () => (int)GroundView.Show, i => { GroundView.Show = (MapGroundShow)i; SetStatus(GroundView.Told); });
        _drops.Add("site-size", "SiteSizeButton", () => Rules.SiteSizes.Select(MapSites.SizeText).ToList(), () => Sites.Size, i => { Sites.Size = i; _uiDirty = true; });
        _drops.Add("site-slope", "SiteSlopeButton", () => Rules.SiteSlopes.Select(MapSites.SlopeText).ToList(), () => Sites.Slope, i => { Sites.Slope = i; _uiDirty = true; });
        _drops.Add("sites", "SitesButton", Sites.List, () => -1, Sites.Pick);
        _drops.Add("grid", "GridLabel", () => Rules.Grids.Select(GridText).ToList(), () => _gridIndex, i => _gridIndex = i);
        _drops.Add("time", "TimeButton", () => Rules.TimeSpeeds.Select(s => TimeText(s)).ToList(), () => _timeIndex, i => { _timeIndex = i; _sky.Speed(Rules.TimeSpeeds[_timeIndex]); });
        _drops.Attach(root);
        _names.Attach(root);
        _idInput = Proto.FindWidget(root, "MapIdInput");
        _nameInput = Proto.FindWidget(root, "MapNameInput");
        _selLabel = Proto.FindWidget(root, "SelectionLabel");
        _bodyLabel = Proto.FindWidget(root, "BodyLabel");
        _templateLabel = Proto.FindWidget(root, "StampTemplateLabel");
        _gridLabel = Proto.FindWidget(root, "GridLabel");
        _countLabel = Proto.FindWidget(root, "CountLabel");
        _propTable = Proto.FindWidget(root, "PropTable");
        _timeButton = Proto.FindWidget(root, "TimeButton");
        (_groundViewButton, _siteSizeButton, _siteSlopeButton, _siteCoastButton) =
            (Proto.FindWidget(root, "GroundViewButton"), Proto.FindWidget(root, "SiteSizeButton"), Proto.FindWidget(root, "SiteSlopeButton"), Proto.FindWidget(root, "SiteCoastButton"));
        _handsButton = Proto.FindWidget(root, "HandsButton");
        _flyButton = Proto.FindWidget(root, "FlyButton");
        _whereLabel = Proto.FindWidget(root, "WhereLabel");
        _gizmoSpaceButton = Proto.FindWidget(root, "GizmoSpaceButton");
        _orbitsButton = Proto.FindWidget(root, "OrbitsButton");
        _stampActionsPanel = Proto.FindWidget(root, "StampActionsPanel");
        _spawnActionsPanel = Proto.FindWidget(root, "SpawnActionsPanel");
        _settlementActionsPanel = Proto.FindWidget(root, "SettlementActionsPanel");
        _houseActionsPanel = Proto.FindWidget(root, "HouseActionsPanel");
        _placeSurfaceBtn = Proto.FindWidget(root, "PlaceSurfaceButton");
        _placeOrbitBtn = Proto.FindWidget(root, "PlaceOrbitButton");
        _placeSpawnBtn = Proto.FindWidget(root, "PlaceSpawnButton");
        _placeRoadBtn = Proto.FindWidget(root, "PlaceRoadButton");
        (_table ??= new PropertyTable(Proto, _interaction, "map", visibleRows: 18)).Detach();

        // Boxes, lanes, spawn points and the like come from the spawn menu's own tab, and aren't picked as props.
        _rows.List(_spawn.MapOnly);

        // The editor owns the world while open: no single-player session.
        _singlePlayer.Leave();

        _view.EnsureCamera();
        RenderFrameContext.MapEditorView = true;
        _ghost.Enter();
        _spawn.Enter(ScreenId, _target);
        (_looking, _bagWarned) = (false, false);
        ActivePlaceTool = MapPlaceTool.None;
        _telescopic.Reset();
        _lastBreadcrumb = string.Empty;
        int frozenIdx = Array.FindIndex(Rules.TimeSpeeds, s => s == 0.0);
        if (frozenIdx >= 0) _timeIndex = frozenIdx;
        _view.Distance = 28f;
        _view.Pitch = 0.65f;
        _view.Yaw = 0.35f;
        _view.FocusOffset = Vector3.Zero;
        _arriving = true;

        RefreshFiles();
        RefreshStampTemplates();
        if (_doc.Entities.Count == 0 && _mapId == NewMapId)
        {
            // Load the first valid playable map (e.g. Sky.yml) instead of silently falling back to a flat NewMap arena!
            var playable = MapFiles.List().FirstOrDefault(f => f.Valid);
            if (playable != null) LoadFile(playable.Id);
            else NewMap();
        }
        _worldDirty = true;
        _uiDirty = true;
    }

    private List<string> ListFiles()
    {
        RefreshFiles();
        return _files.Select(f => f.FileName).ToList();
    }

    private List<string> ListBodies()
    {
        _bodyChoices.Clear();
        _bodyChoices.Add("System");
        foreach (var b in _bodies.AllBodies()) _bodyChoices.Add(b);
        return _bodyChoices;
    }

    private void PickBodyFromDropdown(int index)
    {
        if (index < 0 || index >= _bodyChoices.Count) return;
        string pick = _bodyChoices[index];
        if (pick == "System") { Select(0); Handle("map:view-system"); return; }
        SelectBody(pick);
        FocusSelection();
    }

    private void RefreshStampTemplates()
    {
        _stampTemplates = MapFiles.ListStampables()
            .Where(f => f.Valid && !f.Id.Equals(_mapId, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.Id)
            .ToList();
        if (!_stampTemplates.Contains(_stampTemplate))
            _stampTemplate = _stampTemplates.FirstOrDefault(s => s.Equals("Station", StringComparison.OrdinalIgnoreCase))
                ?? _stampTemplates.FirstOrDefault(s => s.Equals("Arena", StringComparison.OrdinalIgnoreCase))
                ?? _stampTemplates.FirstOrDefault() ?? string.Empty;
    }

    private List<string> ListStampTemplates()
    {
        RefreshStampTemplates();
        return _stampTemplates;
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
        ActivePlaceTool = MapPlaceTool.None;
        _leftAt[_mapId] = _globe.Now;
        Houses.Revert();
        Houses.Close();
        _globe.Forget();
        _names.Detach();
        (_pressed, _townHeld, _nodeHeld, _slid) = (null, null, null, null);
        _root = _overlay = _status = _mapLabel = _idInput = _nameInput = _selLabel = _bodyLabel = _templateLabel = _gridLabel = _countLabel = _timeButton = _handsButton = _flyButton = _whereLabel = _orbitsButton = _stampActionsPanel = _spawnActionsPanel = _settlementActionsPanel = _houseActionsPanel = _placeSurfaceBtn = _placeOrbitBtn = _placeSpawnBtn = _placeRoadBtn = Entity.Null;
        _dragging = _velHandleDrag = false;
    }

    private void RefreshFiles()
    {
        // Playable world maps first (Sky.yml, Solar.yml), then editable level modules (Arena.yml, Lanes.yml, Parkour.yml).
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _files = new List<MapFiles.Entry>();
        foreach (var e in MapFiles.List())
            if (seen.Add(e.Id)) _files.Add(e);
        if (Directory.Exists(Path.GetFullPath(MapFiles.ModulesDirectory)))
        {
            foreach (var e in MapFiles.List(MapFiles.ModulesDirectory))
                if (seen.Add(e.Id)) _files.Add(e);
        }
        int idx = _files.FindIndex(f => f.Id.Equals(_mapId, StringComparison.OrdinalIgnoreCase));
        _fileIndex = idx >= 0 ? idx : 0;
    }

    public bool LoadFile(string id)
    {
        _levels.Clear();
        if (_root != Entity.Null && !_arriving) _leftAt[_mapId] = _globe.Now;
        if (!Read(id)) return false;
        Houses.Revert();
        ResetUndoHistory();
        _arriving = true;
        return true;
    }

    private bool Read(string id)
    {
        string? path = MapFiles.Resolve(id);
        if (path == null) { SetStatus($"No map '{id}'."); return false; }
        if (!MapSerializer.TryLoad(path, out var doc, out string error)) { SetStatus(error); return false; }
        Open(doc, Path.GetFileNameWithoutExtension(path));
        RefreshFiles();
        RefreshStampTemplates();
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
        _globe.Forget();
        (_pressed, _townHeld, _nodeHeld, _slid, _arriving) = (null, null, null, null, false);
        _ghost.Forget();
        _ruler.Clear();
        _telescopic.Reset();
        _lastBreadcrumb = string.Empty;
        ResetUndoHistory();
    }

    public void NewMap()
    {
        _levels.Clear();
        Houses.Revert();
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
        if (Proto.Has<SpawnPointComponent>(e) && _bodies.TryCoordinates(spot.At, out string hitBody, out double lat, out double lon, out _))
        {
            Proto.Edit(e, (ref SpawnPointComponent s) =>
            {
                s.On = hitBody;
                s.Latitude = Math.Round(lat, 6);
                s.Longitude = Math.Round(lon, 6);
                s.Height = 0.0;
                s.Heading = 0f;
            });
            return e;
        }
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
            int houses = Houses.Save();
            _mapId = id;
            _unsaved = false;
            RefreshFiles();
            int left = _ghost.Carried;
            SetStatus($"Saved {path}" + (houses > 0 ? $" and {houses} house {(houses == 1 ? "design" : "designs")}." : string.Empty) + (left > 0 ? $" {left} {(left == 1 ? "thing" : "things")} in your hands or bag {(left == 1 ? "was" : "were")} left out." : string.Empty));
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
            var houses = Houses.Now;
            if (_table.TryHandle(action, widget, text, _props, out int row, out bool changed))
            {
                _propIndex = row;
                if (changed) Changed(houses);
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

            case "map:add-prop":
                var lamp = PlacementSpot();
                _target.Put("Light", lamp with { At = lamp.At + (lamp.Up * 3f).ToDouble() }, out _);
                break;
            case var add when add.StartsWith("map:add-", StringComparison.Ordinal):
                if (Proto.EnumeratePrototypes<SpawnPartPrototype>().FirstOrDefault(p => p.ID.Equals(add["map:add-".Length..], StringComparison.OrdinalIgnoreCase)) is { } part)
                    _target.Put(part, PlacementSpot(), out _);
                break;
            case "map:spawn":
                ActivePlaceTool = MapPlaceTool.None;
                _spawn.Toggle();
                break;

            case "map:sel-prev":
            case "map:sel-next":
                CycleSelection(dir);
                break;
            case "map:duplicate": Duplicate(); break;
            case "map:delete": Delete(); break;
            case "map:focus": FocusSelection(); break;

            case "map:grid": _gridIndex = (_gridIndex + 1) % Rules.Grids.Length; break;
            case "map:grid-back": _gridIndex = (_gridIndex + Rules.Grids.Length - 1) % Rules.Grids.Length; break;

            case "map:site-coast": Sites.Coast = !Sites.Coast; break;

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
            case "map:view-planet": WholePlanet(); break;
            case "map:back": if (!_globe.Back()) SetStatus("There is no earlier view."); break;
            case "map:north": _globe.North(); break;
            case "map:view-level": if (SelectedBody != null) Select(0); Look((Vector3D<double>.Zero, 28f), "The map."); break;
            case "map:orbits-toggle":
                ShowAllOrbits = !ShowAllOrbits;
                SetStatus(ShowAllOrbits ? "Showing all stamp orbits & celestial markers." : "Orbits shown only when zoomed out / selected.");
                break;
            case "map:place-surface":
                BeginPlaceTool(ActivePlaceTool == MapPlaceTool.SurfaceStamp ? MapPlaceTool.None : MapPlaceTool.SurfaceStamp);
                break;
            case "map:place-orbit":
                BeginPlaceTool(ActivePlaceTool == MapPlaceTool.OrbitStamp ? MapPlaceTool.None : MapPlaceTool.OrbitStamp);
                break;
            case "map:place-spawn":
                BeginPlaceTool(ActivePlaceTool == MapPlaceTool.PlanetSpawn ? MapPlaceTool.None : MapPlaceTool.PlanetSpawn);
                break;
            case "map:place-road":
                BeginPlaceTool(ActivePlaceTool == MapPlaceTool.DrawRoad ? MapPlaceTool.None : MapPlaceTool.DrawRoad);
                break;
            case "map:gen-settlement":
                CreateStarterSettlement();
                break;
            case "map:settle-reseed": ReseedSettlement(); break;
            case "map:settle-cycle-lot": CycleSelectedLot(); break;
            case "map:settle-clear-lot": SetSelectedLotOverride(SettlementLotAction.Clear, string.Empty); break;
            case "map:settle-reset-lot": SetSelectedLotOverride(SettlementLotAction.Auto, string.Empty); break;
            case "map:house-edit": EditHouse(); break;
            case "map:house-close": Houses.Close(); BuildProps(); break;
            case "map:house-own": OwnHouse(); break;
            case "map:house-new": NewBuilding(); break;
            case "map:house-add": ChangeHouse(Houses.Add(copy: false)); break;
            case "map:house-copy": ChangeHouse(Houses.Add(copy: true)); break;
            case "map:house-remove": ChangeHouse(Houses.Remove()); break;
            case "map:settle-pop-node": PopLastRoadNode(); break;
            case "map:place-stop":
                BeginPlaceTool(MapPlaceTool.None);
                break;
            case "map:stamp-ground": ApplyStampPreset(StampOrbitPreset.SnapGround); break;
            case "map:stamp-circularize": ApplyStampPreset(StampOrbitPreset.Circularize); break;
            case "map:stamp-equatorial": ApplyStampPreset(StampOrbitPreset.Equatorial); break;
            case "map:stamp-polar": ApplyStampPreset(StampOrbitPreset.Polar); break;
            case "map:stamp-retrograde": ApplyStampPreset(StampOrbitPreset.Retrograde); break;
            case "map:stamp-boost": ApplyStampPreset(StampOrbitPreset.Boost10); break;
            case "map:stamp-brake": ApplyStampPreset(StampOrbitPreset.Brake10); break;
            case "map:spawn-ground": ApplySpawnGroundSnap(lockToPlanet: false); break;
            case "map:spawn-lock-planet": ApplySpawnGroundSnap(lockToPlanet: true); break;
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

    private Snapshot Taken() => new(MapSerializer.Write(_doc), Houses.Now);

    private void ResetUndoHistory()
    {
        _undo.Clear();
        _redo.Clear();
        _lastSnapshot = Taken();
        _snapshotPending = false;
    }

    private void CommitUndoSnapshot()
    {
        var now = Taken();
        if (now == _lastSnapshot) return;
        if (!string.IsNullOrEmpty(_lastSnapshot.Map))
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
        var current = Taken();
        _redo.Push(current);
        var prev = _undo.Pop();
        _doc = MapSerializer.Parse(prev.Map);
        Houses.Restore(prev.Houses);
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
        var current = Taken();
        _undo.Push(current);
        var next = _redo.Pop();
        _doc = MapSerializer.Parse(next.Map);
        Houses.Restore(next.Houses);
        _lastSnapshot = next;
        _unsaved = true;
        _worldDirty = true;
        _uiDirty = true;
        Select(_doc.Find(_selUid) != null ? _selUid : 0);
        SetStatus($"Redo ({_redo.Count} left).");
    }

    /// <summary>The ground in the middle of the view over a planet, else <see cref="PlacementPoint"/> on the grid.</summary>
    private SpawnSpot PlacementSpot() =>
        _globe.Over && (_view.Focus.Length > Rules.NamesFrom || MathF.Abs(_view.Upright.W) < 0.9999f) && _globe.TryUnder(new Vector2(Input.FramebufferSize.X, Input.FramebufferSize.Y) * 0.5f, out var at)
            ? new SpawnSpot(at, _surface.Upright(at)) : new SpawnSpot(Snap(PlacementPoint()).ToDouble(), Quaternion.Identity);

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
        if (Proto.Has<SettlementComponent>(e)) return MapObjectKind.Settlement;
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
        // Beside it: a town is some hundred metres wide.
        float beside = KindOf(source) == MapObjectKind.Settlement ? Rules.TownFrom : Grid * 2f;
        SetPosition(copy, PositionOf(source) + Vector3.Transform(Vector3.UnitX * beside, LevelAt(PositionOf(source))));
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
            _view.MaxDistance = MathF.Max(_view.MaxDistance, body.Distance * 2f);
            if (_globe.Whole(id) is { } whole) _globe.FlyTo(whole);
            else Look(body, string.Empty);
            SetStatus($"Following {id}.");
            _followBody = body.Focus;
            return;
        }
        if (Selected is null) { if (!_globe.Over) _view.FocusOffset = Vector3.Zero; return; }
        if (Houses.Open && TryPickedLot(out var lot)) { _globe.FlyTo(FrontOf(lot)); return; }
        var was = _globe.Now;
        LookAtSelected();
        var to = _globe.Now;
        // It was worked out by looking; over a planet the view flies there instead of jumping.
        (_view.PreciseFocus, _view.Distance) = (was.Focus, was.Distance);
        _globe.FlyTo(to with { Yaw = was.Yaw, Pitch = _globe.Over ? Rules.FlightPitch : was.Pitch });
    }

    private void LookAtSelected()
    {
        if (Selected is not { } e) return;
        if (_selKind == MapObjectKind.Stamp && _stamps.TryWhere(e, out var at, out _, out var hull))
        {
            _view.PreciseFocus = at;
            _view.Distance = MathF.Max(4f, hull.Half.Length() * 2.8f);
            return;
        }
        if (_selKind == MapObjectKind.Spawn && TrySpawnPose(e, out var sAt, out _))
        {
            _view.PreciseFocus = sAt;
            _view.Distance = 12f;
            return;
        }
        if (_selKind == MapObjectKind.Settlement)
        {
            _view.PreciseFocus = TownAt(e);
            _view.Distance = Rules.TownFrom;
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
        _globe.Remember();
        _followBody = null;
        _view.MaxDistance = MathF.Max(_view.MaxDistance, view.Distance * 2f);
        (_view.PreciseFocus, _view.Distance) = (view.Focus, Math.Clamp(view.Distance, 0.3f, _view.MaxDistance));
        SetStatus(said);
    }

    private void WholePlanet()
    {
        if (_sky.Planet() is not { } planet) { SetStatus("This map isn't on a planet of a solar system."); return; }
        _followBody = null;
        _view.MaxDistance = MathF.Max(_view.MaxDistance, planet.Distance * 2f);
        string? id = _globe.Over && _globe.Globe.Ground != null ? _globe.Globe.Id : _bodies.TryPlanet(0, out string home, out _) ? home : null;
        if (id != null && _globe.Whole(id) is { } whole) _globe.FlyTo(whole);
        else Look(planet, string.Empty);
        SetStatus("The whole planet. The wheel goes to what is under the mouse.");
    }

    /// <summary>Flies to a latitude and longitude of the planet in view, or of the one the map is on.</summary>
    public void GoTo(double latitude, double longitude)
    {
        string? id = _globe.Over ? _globe.Globe.Id : _bodies.TryPlanet(0, out string home, out _) ? home : null;
        if (id == null || _globe.Place(id, latitude, longitude, Rules.TownFrom) is not { } place) { SetStatus("There is no planet here to go to."); return; }
        _followBody = null;
        _globe.FlyTo(place);
        SetStatus(string.Create(CultureInfo.InvariantCulture, $"{id} at {latitude:0.####}, {longitude:0.####}."));
    }

    internal void Say(string text) => SetStatus(text);

    /// <summary>Looks at the map as it was left, or else, on a planet, at where players start.</summary>
    private void Arrive()
    {
        _arriving = false;
        if (_leftAt.TryGetValue(_mapId, out var left))
        {
            _view.MaxDistance = MathF.Max(_view.MaxDistance, left.Distance);
            _globe.FlyTo(left, remember: false, atOnce: true);
            return;
        }
        if (!_bodies.TryPlanet(0, out _, out _)) return;
        var start = _doc.Entities.FirstOrDefault(e => Proto.Has<SpawnPointComponent>(e) && Proto.Get<SpawnPointComponent>(e).Kind == SpawnKind.Player);
        if (start != null) _globe.FlyTo(_globe.Now with { Focus = PositionOf(start).ToDouble(), Distance = Rules.PlaceFrom }, remember: false, atOnce: true);
    }

    /// <summary>What is listed as a place, by what the list says of it: towns first, then levels and spawns, then what has a name.</summary>
    internal IEnumerable<(int Uid, string Name)> PlacesOnMap() =>
        Objects().Where(IsPlace).OrderBy(e => KindOf(e) switch { MapObjectKind.Settlement => 0, MapObjectKind.Stamp => 1, MapObjectKind.Spawn => 2, _ => 3 })
            .Select(e => (e.Uid, NameOf(e) is { Length: > 0 } name ? $"{name}   {Describe(e.Uid).Replace($" '{name}'", string.Empty)}" : Describe(e.Uid)));

    private bool IsPlace(MapEntity e) => KindOf(e) is MapObjectKind.Settlement or MapObjectKind.Stamp or MapObjectKind.Spawn or MapObjectKind.Zone or MapObjectKind.Lane || NameOf(e).Length > 0;

    private IEnumerable<(Vector3D<double> At, string Name)> NamedPlaces()
    {
        string Short(MapEntity e) => NameOf(e) is { Length: > 0 } name ? name
            : KindOf(e) == MapObjectKind.Stamp ? Proto.Get<LevelStampComponent>(e).Level : KindOf(e) == MapObjectKind.Spawn ? $"{Proto.Get<SpawnPointComponent>(e).Kind} spawn" : e.Proto;
        // What is selected keeps its own name when names run together.
        foreach (var e in Objects().Where(IsPlace).OrderBy(e => e.Uid == _selUid ? 0 : KindOf(e) == MapObjectKind.Settlement ? 1 : 2))
            yield return (PrecisePositionOf(e), Short(e));
        if (!ShowOrbits) yield break;
        foreach (var (body, at, _) in _rails.Chart(0, 0))
            if (!_globe.Over || body.Id != _globe.Globe.Id) yield return (at, body.Id);
    }

    /// <summary>The middle of a town on the ground, as the map has it now.</summary>
    internal Vector3D<double> TownAt(MapEntity e)
    {
        var town = Proto.Get<SettlementComponent>(e);
        if (!SettlementPlacement.TryMiddle(town, out var way))
        {
            var (x, z) = SettlementPlacement.FlatMiddle(town);
            return new(x, 0.0, z);
        }
        return MapGlobe.TryGet(_bodies, _ground, town.On, out var globe) ? globe.At(way, globe.Radius + globe.Land(way)) : default;
    }

    private void MoveTown(MapEntity e, Vector3D<double> to)
    {
        var town = Proto.Get<SettlementComponent>(e);
        if (!SettlementPlacement.OnPlanet(town)) Proto.Edit(e, (ref SettlementComponent s) => SettlementPlacement.MoveTo(ref s, to.X, to.Z));
        else if (MapGlobe.TryGet(_bodies, _ground, town.On, out var globe)) Proto.Edit(e, (ref SettlementComponent s) => SettlementPlacement.MoveTo(ref s, globe.Way(to)));
    }

    /// <summary>East, up and north where something is, as the turn from X, Y and -Z. Away from planets these are the map's own.</summary>
    private Quaternion LevelAt(Vector3 at)
    {
        if (!MapGlobe.TryFind(_bodies, _ground, _rails, at.ToDouble(), Rules.PlanetReach, out var globe) || (at.ToDouble() - globe.Middle).Length < globe.Radius * 0.5) return Quaternion.Identity;
        var q = globe.Level(at.ToDouble());
        return Quaternion.Normalize(new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W));
    }

    internal bool TrySpawnPose(MapEntity e, out Vector3D<double> at, out Quaternion turn)
    {
        (at, turn) = (default, Quaternion.Identity);
        if (!Proto.Has<SpawnPointComponent>(e)) return false;
        var sp = Proto.Get<SpawnPointComponent>(e);
        if (string.IsNullOrWhiteSpace(sp.On)) return false;
        if (!_bodies.TrySurfacePose(sp.On, sp.Latitude, sp.Longitude, sp.Height, sp.Heading, out int slot, out var localAt, out var localTurn, openIfNeeded: false))
            return false;
        var ships = Core.SystemRegistry.GetSystem<ShipSystem>();
        if (slot != 0 && ships != null && ships.Between(slot, 0, out var pose))
            (at, turn) = (pose.Of(localAt), Quaternion.Normalize(pose.TurnFloat * localTurn));
        else
            (at, turn) = (localAt, localTurn);
        return true;
    }

    private Vector3D<double> PrecisePositionOf(MapEntity e)
    {
        if (Proto.Has<LevelStampComponent>(e) && _stamps.TryWhere(e, out var at, out _, out _)) return at;
        if (Proto.Has<SpawnPointComponent>(e) && TrySpawnPose(e, out var sAt, out _)) return sAt;
        if (Proto.Has<SettlementComponent>(e)) return TownAt(e);
        return Proto.Get<TransformComponent>(e).Position;
    }

    internal Vector3 PositionOf(MapEntity e) => PrecisePositionOf(e).ToFloat();

    internal void SetPosition(MapEntity e, Vector3 p)
    {
        if (Proto.Has<LevelStampComponent>(e)) _stamps.Move(e, p.ToDouble());
        else if (Proto.Has<SettlementComponent>(e)) MoveTown(e, p.ToDouble());
        else if (Proto.Has<SpawnPointComponent>(e) && !string.IsNullOrWhiteSpace(Proto.Get<SpawnPointComponent>(e).On))
        {
            var sp = Proto.Get<SpawnPointComponent>(e);
            if (_bodies.TryBodyPoseInSpace0(sp.On, out var centre, out var rot, out double rBody, out _))
            {
                var local = Vector3D.Transform(p.ToDouble() - centre, Quaternion<double>.Conjugate(rot));
                double r = local.Length;
                if (r > 1.0)
                {
                    var (lat, lon) = Asswipe.Shared.Data.Space.SolarSystem.Coordinates(local / r);
                    double baseR = rBody;
                    if (_bodies.PlanetOf(sp.On) is var pl && pl != Entity.Null)
                    {
                        var gSys = Core.SystemRegistry.GetSystem<Asswipe.Shared.Systems.Ground.GroundSystem>();
                        if (gSys?.Soon(pl.Get<Asswipe.Shared.Components.Planet.PlanetComponent>()) is { } g)
                            baseR = g.Radius + g.Underfoot(local / r);
                    }
                    double h = Math.Round(r - baseR, 3);
                    Proto.Edit(e, (ref SpawnPointComponent s) =>
                    {
                        (s.Latitude, s.Longitude, s.Height) = (Math.Round(lat, 6), Math.Round(lon, 6), h);
                    });
                }
            }
        }
        else PutAt(e, p);
    }

    /// <summary>Moves something sideways. It stays as high over the ground as it was.</summary>
    public void Slide(MapEntity e, Vector3 to)
    {
        if (Proto.Has<LevelStampComponent>(e) && Proto.Get<LevelStampComponent>(e) is { On.Length: > 0, Moves: false } stamp)
        {
            SetPosition(e, to);
            Proto.Edit(e, (ref LevelStampComponent s) => s.Height = stamp.Height);
            _stamps.Invalidate(e);
        }
        else if (Proto.Has<SpawnPointComponent>(e) && Proto.Get<SpawnPointComponent>(e) is var spawn && !string.IsNullOrWhiteSpace(spawn.On))
        {
            SetPosition(e, to);
            Proto.Edit(e, (ref SpawnPointComponent s) => s.Height = spawn.Height);
        }
        else if (!Proto.Has<SettlementComponent>(e) && !Proto.Has<LevelStampComponent>(e) && Work.On && Work.Over(PositionOf(e).ToDouble()) is var over && Math.Abs(over) < Rules.GroundedTo)
            PutAt(e, Work.From(Work.To(to.ToDouble()), over).ToFloat());
        else SetPosition(e, to);
    }

    private void PutAt(MapEntity e, Vector3 p) => Proto.Edit(e, (ref TransformComponent t) => t.Position = p.ToDouble());
    private void PutAt(MapEntity e, Vector3D<double> p) => Proto.Edit(e, (ref TransformComponent t) => t.Position = p);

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
        if (_selKind == MapObjectKind.Spawn && !string.IsNullOrWhiteSpace(Proto.Get<SpawnPointComponent>(e).On))
        {
            Proto.Edit(e, (ref SpawnPointComponent s) => s.Heading = (float)Math.IEEERemainder(s.Heading - degrees, 360.0));
            Edited();
            return;
        }
        if (_selKind == MapObjectKind.Settlement)
        {
            Proto.Edit(e, (ref SettlementComponent s) => SettlementPlacement.Turn(ref s, degrees));
            Edited();
            return;
        }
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
            MapObjectKind.Spawn => $"{Proto.Get<SpawnPointComponent>(e).Kind} spawn {name}" + (Proto.Get<SpawnPointComponent>(e).On is { Length: > 0 } onB ? $" on {onB}" : ""),
            MapObjectKind.Stamp => EditorStampSystem.Describe(Proto.Get<LevelStampComponent>(e)) + (_stamps.Refused(e) ? " (can't be placed)" : string.Empty),
            MapObjectKind.Settlement => $"{Proto.Get<SettlementComponent>(e).Style} {name} ({Proto.Get<SettlementComponent>(e).Edges?.Count ?? 0} roads)",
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
            var pos = KindOf(e) == MapObjectKind.Spawn && TrySpawnPose(e, out var sAt, out _)
                ? sAt : KindOf(e) == MapObjectKind.Settlement ? TownAt(e) : Proto.Get<TransformComponent>(e).Position;
            if (_globe.Over && _globe.Globe.Hides(rayOrigin, pos)) continue;
            if (!EditorViewport.TryProject(pos, out Vector2 screen)) continue;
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
        if (_stamps.Pick(Objects().Where(e => KindOf(e) == MapObjectKind.Stamp), rayOrigin, rayDir, MathF.Max(Rules.Reach, _view.Distance * 8f), out float far) is { } stamp && far < best) { best = far; uid = stamp.Uid; }
        // Clicking any generated building in a settlement selects that settlement AND highlights the clicked lot for per-lot overrides!
        foreach (var e in Objects())
        {
            if (KindOf(e) != MapObjectKind.Settlement) continue;
            var live = _patch.EntityOf(e.Uid);
            if (live != Entity.Null && _settlements.TryPickLot(live, rayOrigin, rayDir, MathF.Max(Rules.Reach, _view.Distance * 8f), out var lot))
            {
                float d = (float)(lot.Position - rayOrigin).Length;
                if (d < best)
                {
                    best = d;
                    uid = e.Uid;
                    _selectedLotKey = lot.LotKey;
                    _selectedLotBuilding = lot.BuildingId;
                    _selectedLotAnchored = lot.Anchored;
                    if (Houses.Open) Houses.Edit(lot.BuildingId);
                }
            }
        }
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
        float speed = MathF.Max(Rules.SlowestFlight, _view.Distance * Rules.FlySpeed) * (fast ? Rules.FastFlight : 1f) * deltaTime;
        _followBody = null;
        if (_globe.Over && !_looking)
        {
            // Over a planet ahead is along the ground, however steeply one looks down on it.
            float Held(Key plus, Key minus) => ctrl ? 0f : (Input.IsKeyDownRaw(plus) ? 1f : 0f) - (Input.IsKeyDownRaw(minus) ? 1f : 0f);
            float rise = (Input.IsKeyDownRaw(Key.Space) ? 1f : 0f) - (ctrl && !letters ? 1f : 0f);
            _globe.Go(Held(Key.W, Key.S) * speed, Held(Key.D, Key.A) * speed, rise * speed);
            return;
        }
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
            if (ActivePlaceTool != MapPlaceTool.None) BeginPlaceTool(MapPlaceTool.None);
            else if (_ruler.On) Handle("map:ruler");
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
            else if (Input.IsKeyPressedRaw(Key.Home)) Handle("map:north");
            else if (Input.IsKeyPressedRaw(Key.Backspace)) Handle("map:back");
            else if (Input.IsKeyPressedRaw(Key.P)) Handle("map:places-dropdown");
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
                // Along east, north and up where the thing is, whichever of them the view is turned to.
                var level = LevelAt(PositionOf(_selUid));
                (forward, right) = (Vector3.Transform(forward, Quaternion.Conjugate(level)), Vector3.Transform(right, Quaternion.Conjugate(level)));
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
                {
                    var to = PositionOf(_selUid) + Vector3.Transform(nudge, level) * Grid * (shift ? 4f : 1f);
                    if (nudge.Y == 0f && Selected is { } slides) { Slide(slides, to); Edited(); }
                    else SetPosition(_selUid, to);
                }
            }
        }

        if (Input.IsMouseCapturedByUi && _pressed == null && !_dragging && !Gizmo.Dragging && !_velHandleDrag || Input.CursorMode == EngineCursorMode.Raw) return;

        if (UpdatePressed()) return;

        // Interactive click-to-place planetary / orbital stamp & spawn modes win over normal selection.
        if (ActivePlaceTool != MapPlaceTool.None)
        {
            UpdatePlacementTool();
            return;
        }

        if (_ruler.On)
        {
            if (!Input.IsMouseButtonPressed(MouseButton.Left) || !_surface.TryMouse(0.0, out var spot)) return;
            _ruler.Click(spot.At);
            if (_ruler.Length is { } length) SetStatus($"{StampForm.Metres(length)} ({length.ToString("0.###", CultureInfo.InvariantCulture)} m)");
            return;
        }

        // Interactive 3D orbital velocity handle (KSP maneuver node style) wins over gizmo & picking when hovered/dragged.
        if (!_dragging && !Gizmo.Dragging && UpdateVelHandle()) return;

        // The selected brush, prop, or stamp gets a move / rotate / scale gizmo; its handles win over picking and plane drags.
        if (!_dragging && UpdateGizmo()) return;

        if (Input.IsMouseButtonPressed(MouseButton.Left) && EditorViewport.TryMouseRay(out var origin, out var dir))
        {
            bool alt = Input.IsKeyDownRaw(Key.AltLeft) || Input.IsKeyDownRaw(Key.AltRight); // then the game itself lets the hands click
            if (!alt && _ghost.Click(origin, dir) || alt && _ghost.Grabbing) return;
            if (HoldNode() || HoldTown()) return;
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
                if (Press(body, twice)) return;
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
                var picked = _doc.Find(uid);
                _surfaceDrag = picked != null && KindOf(picked) == MapObjectKind.Stamp && Proto.Get<LevelStampComponent>(picked).On.Length > 0;
                _spawnSurfaceDrag = picked != null && KindOf(picked) == MapObjectKind.Spawn && !string.IsNullOrWhiteSpace(Proto.Get<SpawnPointComponent>(picked).On);
                if (_surfaceDrag || _spawnSurfaceDrag)
                {
                    _stampDown = Input.MousePosition;
                    _dragging = true;
                    SetStatus($"Drag {Describe(uid)} over its planet. Height stays fixed.");
                    return;
                }
                if (Work.On && Selected is { } stands && _selKind != MapObjectKind.Settlement && Work.Over(PositionOf(uid).ToDouble()) is var over && Math.Abs(over) < Rules.GroundedTo
                    && _globe.TryUnder(Input.MousePosition, out var under))
                {
                    _slid = (Work.To(PositionOf(uid).ToDouble()) - Work.To(under), over, MapMath.Euler(Proto.GetEuler(stands)), PositionOf(uid));
                    (_stampDown, _dragging) = (Input.MousePosition, true);
                    SetStatus($"Selected {Describe(uid)}. Drag it along the ground.");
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
            else if (!Press(null, twice)) Select(0);
        }

        if (_dragging)
        {
            if (!Input.IsMouseButtonDown(MouseButton.Left) || _selKind == null) { _dragging = false; _surfaceDrag = _spawnSurfaceDrag = false; _townHeld = null; _nodeHeld = null; _slid = null; return; }
            if (_nodeHeld != null) { DragNode(); return; }
            if (_slid != null) { DragAlong(); return; }
            if (_townHeld != null) { DragTown(); return; }
            if ((_surfaceDrag || _spawnSurfaceDrag) && Selected is { } anchored)
            {
                if (Vector2.DistanceSquared(Input.MousePosition, _stampDown) > 4f &&
                    EditorViewport.TryMouseRay(out var eye, out var ray) &&
                    (_surfaceDrag ? _stamps.DragSurface(anchored, eye, ray) : _stamps.DragSpawnSurface(anchored, eye, ray)))
                {
                    _stampDown = Input.MousePosition;
                    Edited();
                    BuildProps();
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

    /// <summary>The ground was pressed on. Let go there, it is a click: what was selected isn't any more. Moved, the ground goes along.</summary>
    private bool Press(string? body, bool twice)
    {
        if (!_globe.Over || body != null && body != _globe.Globe.Id || !_globe.Hold(Input.MousePosition)) return false;
        _pressed = (Input.MousePosition, body, twice, false);
        return true;
    }

    private bool UpdatePressed()
    {
        if (_pressed is not { } pressed) return false;
        bool moved = pressed.Moved || Vector2.Distance(Input.MousePosition, pressed.Down) > Rules.DragFrom;
        if (Input.IsMouseButtonDown(MouseButton.Left))
        {
            _pressed = pressed with { Moved = moved };
            if (moved) _globe.Drag(Input.MousePosition);
            return true;
        }
        _pressed = null;
        var held = _globe.Held;
        _globe.Release();
        if (moved) return true;
        if (pressed.Twice && held is { } at)
        {
            _globe.FlyTo(_globe.Now with { Focus = at, Distance = MathF.Max(Rules.PlaceFrom, _view.Distance * Rules.DiveShare) });
            return true;
        }
        if (pressed.Body != null) SelectBody(pressed.Body);
        else Select(0);
        return true;
    }

    /// <summary>A town that is selected already is dragged by its marker or any of its buildings.</summary>
    private bool HoldTown()
    {
        if (_selKind != MapObjectKind.Settlement || Selected is not { } town || !EditorViewport.TryMouseRay(out var origin, out var dir)
            || !Pick(origin, dir, Input.MousePosition, out int uid) || uid != _selUid || !TryGround(out var at)) return false;
        (_townHeld, _stampDown, _dragging) = (at - TownAt(town), Input.MousePosition, true);
        _uiDirty = true;
        BuildProps();
        return true;
    }

    private void DragTown()
    {
        if (_townHeld is not { } off || Selected is not { } town || Vector2.Distance(Input.MousePosition, _stampDown) <= Rules.DragFrom || !TryGround(out var at)) return;
        _stampDown = new Vector2(float.MinValue);
        MoveTown(town, at - off);
        Edited();
        SetStatus($"Moving {Describe(town.Uid)}. It is built again where you let go.");
    }

    /// <summary>A point of the selected town's roads is dragged by its dot.</summary>
    private bool HoldNode()
    {
        if (_selKind != MapObjectKind.Settlement || !Handles || Selected is not { } town) return false;
        var comp = Proto.Get<SettlementComponent>(town);
        float nearest = Rules.NodePick;
        int? held = null;
        foreach (var node in comp.Nodes ?? [])
            if (EditorViewport.TryProject(NodeWorldPos(comp, node), out var at, 1f) && Vector2.Distance(at, Input.MousePosition) is var off && off < nearest) (held, nearest) = (node.Id, off);
        if (held == null) return false;
        (_nodeHeld, _stampDown, _dragging) = (held, Input.MousePosition, true);
        return true;
    }

    private void DragNode()
    {
        if (_nodeHeld is not { } id || Selected is not { } town || Vector2.Distance(Input.MousePosition, _stampDown) <= Rules.DragFrom || !TryGround(out var at)) return;
        _stampDown = new Vector2(float.MinValue);
        bool planet = SettlementPlacement.OnPlanet(Proto.Get<SettlementComponent>(town));
        if (planet && !_globe.Over) return;
        var to = planet ? _globe.Globe.Way(at) : at;
        Proto.Edit(town, (ref SettlementComponent s) => SettlementPlacement.MoveNode(ref s, id, to));
        Edited();
        SetStatus($"Moving road point {id}. The town is built again where you let go.");
    }

    /// <summary>What stands on the ground goes along it, on the lines of the grid, and leans with the planet.</summary>
    private void DragAlong()
    {
        if (_slid is not { } slid || Selected is not { } e || Vector2.Distance(Input.MousePosition, _stampDown) <= Rules.DragFrom || !_globe.TryUnder(Input.MousePosition, out var under)) return;
        _stampDown = new Vector2(float.MinValue);
        var toD = Work.From(MapWorkArea.Snap(Work.To(under) + slid.Off, Grid), slid.Over);
        var to = toD.ToFloat();
        if ((toD - PrecisePositionOf(e)).LengthSquared < 1e-6) return;
        PutAt(e, toD);
        if (Vector3.Distance(to, slid.From) > Rules.LeansAfter)
        {
            var turned = Quaternion.Normalize(LevelAt(to) * Quaternion.Conjugate(LevelAt(slid.From)) * slid.Turned);
            Proto.SetEuler(e, QuaternionExtensions.ToEulerZYX(turned) * (180f / MathF.PI));
        }
        Edited();
    }

    private bool TryGround(out Vector3D<double> at)
    {
        if (_globe.TryUnder(Input.MousePosition, out at)) return true;
        if (_globe.Over || !_surface.TryMouse(0.0, out var spot)) return false;
        at = spot.At;
        return true;
    }

    // =====================================================================================================
    // Gizmo (brushes and props)
    // =====================================================================================================

    /// <summary>Move (grid snapped), rotate (15 deg snaps) and scale for the selected brush (its size in metres) or prop (its scale).</summary>
    public TransformGizmo Gizmo { get; } = new() { ShowScale = true, Local = true, RotateSnapDegrees = 15f };

    public Vector3D<double> EyePosition => SkeletonHierarchy.IsAlive(_view.Camera)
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
        if (Selected is { } town && _selKind == MapObjectKind.Settlement)
        {
            position = PositionOf(town);
            rotation = LevelAt(position);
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
            Carry(stamp, position);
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
        if (Selected is { } town && _selKind == MapObjectKind.Settlement)
        {
            var turned = Quaternion.Normalize(Quaternion.Conjugate(LevelAt(PositionOf(town))) * rotation);
            if (turned.W < 0f) turned = -turned;
            // Extract pure twist around the local up (Y) axis so X/Z tilt doesn't inject bogus yaw.
            float twistLen = MathF.Sqrt(turned.Y * turned.Y + turned.W * turned.W);
            float yaw = twistLen > 1e-5f ? 2f * MathF.Atan2(turned.Y, turned.W) * 180f / MathF.PI : 0f;
            SetPosition(town, position);
            if (MathF.Abs(yaw) > 0.01f) Proto.Edit(town, (ref SettlementComponent s) => SettlementPlacement.Turn(ref s, yaw));
            Edited();
            return;
        }
        Vector3 euler = QuaternionExtensions.ToEulerZYX(rotation) * (180f / MathF.PI);
        euler = new Vector3(MathF.Round(euler.X, 3), MathF.Round(euler.Y, 3), MathF.Round(euler.Z, 3));
        _keptRotation = Quaternion.Normalize(rotation); _keptEuler = euler; _hasKept = true;
        if (Selected is not { } e || _selKind is not (MapObjectKind.Brush or MapObjectKind.Prop)) return;
        Carry(e, position);
        Proto.SetEuler(e, euler);
        if (_selKind == MapObjectKind.Brush) Proto.Edit(e, (ref MapBrushComponent b) => b.Size = Vector3.Max(scale, new Vector3(0.05f)));
        else Proto.Edit(e, (ref TransformComponent t) => t.Scale = Vector3.Max(scale, new Vector3(0.01f)));
        Edited();
    }

    /// <summary>A handle that goes along the ground is dragged, not one that lifts.</summary>
    private bool Sideways => Gizmo.Active is TransformGizmo.Handle.MoveX or TransformGizmo.Handle.MoveY or TransformGizmo.Handle.MoveZ && Gizmo.DragDelta.LengthSquared() > 0f
        && MathF.Abs(Vector3.Dot(Vector3.Normalize(Gizmo.DragDelta), Vector3.Transform(Vector3.UnitY, Gizmo.Frame))) < 0.1f;

    private void Carry(MapEntity e, Vector3 to)
    {
        if (Sideways) Slide(e, to);
        else SetPosition(e, to);
    }

    /// <summary>What stands on the ground has handles when it is big enough to see. What is in orbit always has.</summary>
    internal bool Handles => !_globe.Over || Gizmo.Dragging || _view.Distance < Rules.HandlesTo
        || Selected is { } e && _selKind == MapObjectKind.Stamp && Proto.Get<LevelStampComponent>(e) is var stamp && (stamp.Velocity != Vector3.Zero || Math.Abs(stamp.Height) > Rules.HandlesTo);

    /// <summary>Runs the gizmo for the selection; true while the mouse is on (or dragging) one of its handles.</summary>
    private bool UpdateGizmo()
    {
        if (!Handles || !TryGizmoTarget(out var position, out var rotation, out var scale)) return false;
        Gizmo.MoveSnap = Grid;
        Gizmo.Frame = LevelAt(position);
        Gizmo.ShowScale = _selKind is not (MapObjectKind.Stamp or MapObjectKind.Settlement);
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
        bool Waits(MapEntity e) => drags && e.Uid == _selUid && (Proto.Has<LevelStampComponent>(e) || Proto.Has<SettlementComponent>(e));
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
        if (Houses.Open && _selKind != MapObjectKind.Settlement) Houses.Close();
        Houses.Build();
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
        var houses = Houses.Now;
        if (!PropertyTable.Apply(_props[at], value)) return false;
        Changed(houses);
        return true;
    }

    /// <summary>A row was set. Turning to another page of the house editor changes nothing.</summary>
    private void Changed(System.Collections.Immutable.ImmutableSortedDictionary<string, string> housesBefore)
    {
        if (!Houses.Open || !ReferenceEquals(housesBefore, Houses.Now)) Edited();
        BuildProps();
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
        string file = _files.FirstOrDefault(f => f.Id.Equals(_mapId, StringComparison.OrdinalIgnoreCase))?.FileName
            ?? (_mapId.Length > 0 ? $"{_mapId}.yml" : "(no map)");
        SetText(_mapLabel, file);
        string activeBody = ActiveBodyForTools() ?? "System";
        SetText(_bodyLabel, $"Body: {activeBody}");
        SetText(_templateLabel, $"Template: {(_stampTemplate.Length > 0 ? _stampTemplate : "(none)")}");
        SetText(_selLabel, SelectedBody is { } id ? $"{id} (initial orbit)" : _selKind == null ? "Nothing selected (click)" : Describe(_selUid));
        SetText(_gridLabel, GridText(Grid) + " (G)");
        SetText(_groundViewButton, $"Colour ground: {MapGroundView.Names[(int)GroundView.Show].ToLowerInvariant()}");
        SetText(_siteSizeButton, MapSites.SizeText((float)Sites.Wish.Size));
        SetText(_siteSlopeButton, MapSites.SlopeText((float)Sites.Wish.Steepest));
        SetText(_siteCoastButton, Sites.Coast ? "Coast only" : "Anywhere");
        SetText(_orbitsButton, ShowAllOrbits ? "Orbits: all" : "Orbits: auto");
        SetText(_timeButton, TimeText(Rules.TimeSpeeds[_timeIndex]));
        SetText(_handsButton, _ghost.Grabbing ? "Hands: on" : "Hands: off");
        SetText(_flyButton, _looking ? "Look: Alt=mouse" : "Look (V)");
        SetText(_placeSurfaceBtn, ActivePlaceTool == MapPlaceTool.SurfaceStamp ? "* Surface *" : "Place Surface");
        SetText(_placeOrbitBtn, ActivePlaceTool == MapPlaceTool.OrbitStamp ? "* Orbit *" : "Place Orbit");
        SetText(_placeSpawnBtn, ActivePlaceTool == MapPlaceTool.PlanetSpawn ? "* Spawn *" : "Planet Spawn");
        SetText(_placeRoadBtn, ActivePlaceTool == MapPlaceTool.DrawRoad ? "* Road *" : "Draw Road");

        if (_stampActionsPanel.IsAlive() && _stampActionsPanel.Has<WidgetComponent>())
            _stampActionsPanel.Get<WidgetComponent>().Visible = _selKind == MapObjectKind.Stamp;
        if (_spawnActionsPanel.IsAlive() && _spawnActionsPanel.Has<WidgetComponent>())
            _spawnActionsPanel.Get<WidgetComponent>().Visible = _selKind == MapObjectKind.Spawn && _bodies.Landable().Any();
        if (_settlementActionsPanel.IsAlive() && _settlementActionsPanel.Has<WidgetComponent>())
            _settlementActionsPanel.Get<WidgetComponent>().Visible = _selKind == MapObjectKind.Settlement && !Houses.Open;
        if (_houseActionsPanel.IsAlive() && _houseActionsPanel.Has<WidgetComponent>())
            _houseActionsPanel.Get<WidgetComponent>().Visible = Houses.Open;

        string tele = _telescopic.Breadcrumb;
        string levelChain = string.Join(" > ", _levels.Names.Append(_mapId));
        SetText(_whereLabel, string.IsNullOrEmpty(tele) || tele == "Local Origin"
            ? string.Join(" > ", _sky.Names().Concat(_levels.Names).Append(_mapId))
            : $"{tele} | {levelChain}");
        var counts = Objects().GroupBy(e => KindOf(e)!.Value).ToDictionary(k => k.Key, k => k.Count());
        int Count(MapObjectKind kind) => counts.GetValueOrDefault(kind);
        SetText(_countLabel, $"{_mapId}{(_unsaved ? "*" : "")}: {Count(MapObjectKind.Stamp)} stp, {Count(MapObjectKind.Spawn)} spw, {Count(MapObjectKind.Brush)} box, {Count(MapObjectKind.Prop)} prp");
    }

    // =====================================================================================================
    // Planetary & Orbital Placement Tools + 3D Velocity Maneuver Handle
    // =====================================================================================================

    /// <summary>The celestial body that planetary/orbital tools target right now.</summary>
    internal string? ActiveBodyForTools()
    {
        if (SelectedBody is { Length: > 0 } selBody) return selBody;
        if (Selected is { } e)
        {
            if (_selKind == MapObjectKind.Stamp && Proto.Get<LevelStampComponent>(e).On is { Length: > 0 } sOn) return sOn;
            if (_selKind == MapObjectKind.Spawn && Proto.Get<SpawnPointComponent>(e).On is { Length: > 0 } spOn) return spOn;
        }
        if (_telescopic.ActiveBodyId is { Length: > 0 } tele) return tele;
        if (_bodies.TryPlanet(0, out string home, out _)) return home;
        return _bodies.AllBodies().FirstOrDefault();
    }

    private void BeginPlaceTool(MapPlaceTool tool, bool say = true)
    {
        if (tool != MapPlaceTool.None && (_spawn.IsOpen || _spawn.Placing)) _spawn.Close();
        ActivePlaceTool = tool;
        _aim.Forget();
        _names.Note = null;
        _placePreviewValid = false;
        _placePreviewPath.Clear();
        _placeHeading = 0f;
        _placeHeight = 0.0;
        _placeInclination = 0.0;
        if (tool == MapPlaceTool.OrbitStamp)
        {
            string? body = ActiveBodyForTools();
            _placeOrbitAlt = body != null ? _stamps.SafeOrbitAltitude(body) : 300.0;
            if (body != null && _view.Distance < 600f && _sky.Frame(body) is { } frame)
                Look(frame, $"Place Orbit ({_stampTemplate}) round {body}: click orbit plane | Wheel: alt | Shift+Wheel: incl | RMB/Esc: stop.");
            else
                SetStatus($"Place Orbit ({_stampTemplate}) round {body ?? "planet"}: click orbit plane | Wheel: alt | Shift+Wheel: incl.");
        }
        else if (tool == MapPlaceTool.SurfaceStamp)
        {
            if (string.IsNullOrEmpty(_stampTemplate)) { ActivePlaceTool = MapPlaceTool.None; SetStatus("No stampable level templates available."); return; }
            SetStatus($"Place Surface ({_stampTemplate}): click planet (from far, the first click flies there) | Wheel: heading | Shift+Wheel: height | RMB/Esc: stop.");
        }
        else if (tool == MapPlaceTool.PlanetSpawn)
        {
            SetStatus("Planet Spawn: click any planet surface | Wheel: heading | RMB/Esc: stop.");
        }
        else if (tool == MapPlaceTool.DrawRoad)
        {
            _roadLastNodeId = -1;
            SetStatus("Draw Road: click points on planet to lay roads & auto-pick buildings | RMB: new branch | Esc: stop.");
        }
        else
        {
            _roadLastNodeId = -1;
            if (say) SetStatus("Placement tool stopped.");
        }
        _uiDirty = true;
    }

    private void ApplyStampPreset(StampOrbitPreset preset)
    {
        if (Selected is not { } e || _selKind != MapObjectKind.Stamp) { SetStatus("Select a stamp first."); return; }
        if (!_stamps.ApplyPreset(e, preset, out string msg)) { SetStatus(msg); return; }
        Edited();
        BuildProps();
        SetStatus(msg);
    }

    private void ApplySpawnGroundSnap(bool lockToPlanet)
    {
        if (Selected is not { } e || _selKind != MapObjectKind.Spawn) { SetStatus("Select a spawn point first."); return; }
        var sp = Proto.Get<SpawnPointComponent>(e);
        if (lockToPlanet || string.IsNullOrWhiteSpace(sp.On))
        {
            var landable = _bodies.Landable().ToList();
            string? body = !string.IsNullOrWhiteSpace(sp.On) && landable.Contains(sp.On) ? sp.On
                : ActiveBodyForTools() is { Length: > 0 } ab && landable.Contains(ab) ? ab
                : _bodies.TryPlanet(0, out string home, out _) && landable.Contains(home) ? home
                : landable.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(body)) { SetStatus("No landable planet in this map."); return; }
            var curPos = PositionOf(e).ToDouble();
            if (_bodies.TryCoordinates(curPos, out string hitBody, out double lat, out double lon, out _) && hitBody == body)
            {
                Proto.Edit(e, (ref SpawnPointComponent s) => { s.On = body; s.Latitude = Math.Round(lat, 6); s.Longitude = Math.Round(lon, 6); s.Height = 0.0; });
            }
            else if (_bodies.TryBodyPoseInSpace0(body, out var centre, out var rot, out _, out _))
            {
                var local = Vector3D.Transform(curPos - centre, Quaternion<double>.Conjugate(rot));
                if (local.Length > 1.0)
                {
                    var (cLat, cLon) = Asswipe.Shared.Data.Space.SolarSystem.Coordinates(Vector3D.Normalize(local));
                    Proto.Edit(e, (ref SpawnPointComponent s) => { s.On = body; s.Latitude = Math.Round(cLat, 6); s.Longitude = Math.Round(cLon, 6); s.Height = 0.0; });
                }
                else
                {
                    Proto.Edit(e, (ref SpawnPointComponent s) => { s.On = body; s.Height = 0.0; });
                }
            }
            Edited();
            BuildProps();
            SetStatus($"Locked {Describe(e.Uid)} to {body} surface (h=0).");
            return;
        }
        Proto.Edit(e, (ref SpawnPointComponent s) => s.Height = 0.0);
        Edited();
        BuildProps();
        SetStatus($"Snapped {Describe(e.Uid)} to ground (h=0).");
    }

    /// <summary>Where a tool puts things: the spot that was flown to, or what is under the mouse.</summary>
    private bool TryPlaceRay(Vector3D<double> origin, Vector3 dir, out string body, out double lat, out double lon, out Vector3D<double> at, out Quaternion level)
    {
        if (_globe.Over && _globe.Globe.Ground != null)
        {
            (body, lat, lon, level) = (_globe.Globe.Id, 0.0, 0.0, Quaternion.Identity);
            if (!_aim.TryAt(Input.MousePosition, out at)) return false;
            (lat, lon) = _globe.Globe.Coordinates(at);
            var q = _globe.Globe.Level(at);
            level = Quaternion.Normalize(new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W));
            return true;
        }
        return _bodies.TryRayBody(origin, dir, out body, out lat, out lon, out at, out level, landableOnly: true);
    }

    /// <summary>Says beside the preview what is wrong with the ground there, and turns it red. It can be put there all the same: a dock belongs in the water.</summary>
    private string? Warn(string body, double lat, double lon, double half, Vector3D<double> at)
    {
        if (!_globe.Over || _globe.Globe.Id != body || _globe.Globe.Ground is not { } ground) return null;
        string? wrong = GroundSite.Of(ground, SettlementPlacement.Direction(lat, lon), Math.Max(1.0, half)).Wrong(Rules.PlaceSteepest);
        if (wrong == null) return null;
        _placePreviewClear = false;
        _names.Note = (at, wrong);
        return wrong;
    }

    private void UpdatePlacementTool()
    {
        if (Input.IsMouseButtonPressed(MouseButton.Right))
        {
            if (ActivePlaceTool == MapPlaceTool.DrawRoad && _roadLastNodeId >= 0)
            {
                _roadLastNodeId = -1;
                SetStatus("Road branch lifted — click anywhere to start a new road branch, or RMB/Esc again to stop.");
                return;
            }
            BeginPlaceTool(MapPlaceTool.None);
            return;
        }

        bool shift = Input.IsKeyDownRaw(Key.ShiftLeft) || Input.IsKeyDownRaw(Key.ShiftRight);
        float wheel = Input.ScrollDelta.Y;
        bool far = ActivePlaceTool != MapPlaceTool.OrbitStamp && _aim.Far;
        if (MathF.Abs(wheel) > 0.0001f && !far)
        {
            if (ActivePlaceTool == MapPlaceTool.SurfaceStamp)
            {
                if (shift) _placeHeight = Math.Round(_placeHeight + MathF.Sign(wheel) * MathF.Max(1f, Grid), 2);
                else _placeHeading = (float)Math.IEEERemainder(_placeHeading + MathF.Sign(wheel) * 15.0, 360.0);
            }
            else if (ActivePlaceTool == MapPlaceTool.OrbitStamp)
            {
                if (shift) _placeInclination = Math.Clamp(_placeInclination + MathF.Sign(wheel) * 15.0, -90.0, 90.0);
                else _placeOrbitAlt = Math.Clamp(Math.Round(_placeOrbitAlt * (wheel > 0 ? 1.12 : 0.89), 1), 10.0, 5_000_000.0);
            }
            else if (ActivePlaceTool == MapPlaceTool.PlanetSpawn)
            {
                _placeHeading = (float)Math.IEEERemainder(_placeHeading + MathF.Sign(wheel) * 15.0, 360.0);
            }
        }

        _placePreviewValid = false;
        _placePreviewPath.Clear();
        _names.Note = null;
        if (!EditorViewport.TryMouseRay(out var origin, out var dir)) return;
        bool click = Input.IsMouseButtonPressed(MouseButton.Left);
        if (click && ActivePlaceTool != MapPlaceTool.OrbitStamp && _aim.Dive(Input.MousePosition))
        {
            SetStatus("Flying down. Click again to place it here, or move the mouse first.");
            click = false;
        }

        if (ActivePlaceTool == MapPlaceTool.SurfaceStamp)
        {
            if (!TryPlaceRay(origin, dir, out string body, out double lat, out double lon, out _, out _))
                return;
            var spec = new LevelStampComponent
            {
                Level = _stampTemplate,
                On = body,
                Latitude = Math.Round(lat, 6),
                Longitude = Math.Round(lon, 6),
                Height = _placeHeight,
                Heading = _placeHeading
            };
            bool fine = _levelStamps.TryPreview(spec, new TransformComponent(), 0, _placePreviewPath, out int slot, out var at, out var turn, out var hull, out string err);
            var ships = Core.SystemRegistry.GetSystem<ShipSystem>();
            if (slot != 0 && ships != null && ships.Between(slot, 0, out var pose)) (at, turn) = (pose.Of(at), Quaternion.Normalize(pose.TurnFloat * turn));
            (_placeStampSpec, _placePreviewAt, _placePreviewTurn, _placePreviewHull, _placePreviewValid, _placePreviewClear, _placePreviewError) =
                (spec, at, turn, hull, at != default, fine, err);
            string? wrong = fine ? Warn(body, lat, lon, Math.Max(hull.Half.X, hull.Half.Z), at) : err;
            if (!fine) _names.Note = (at, err);

            if (click)
            {
                if (!fine) { SetStatus(err); return; }
                var entry = _doc.Add("LevelStamp");
                SetName(entry, UniqueName(_stampTemplate.ToLowerInvariant()));
                Proto.Edit(entry, (ref LevelStampComponent s) => s = spec);
                Added(entry);
                SetStatus($"Stamped {_stampTemplate} on {body} ({spec.Latitude:0.##}, {spec.Longitude:0.##}, h={spec.Height:0.#} m).{(wrong != null ? $" Careful: {wrong}." : "")}");
                if (!shift) BeginPlaceTool(MapPlaceTool.None, say: false);
            }
            return;
        }

        if (ActivePlaceTool == MapPlaceTool.OrbitStamp)
        {
            string? body = ActiveBodyForTools();
            if (string.IsNullOrEmpty(body) || !_bodies.TryBodyPoseInSpace0(body, out var centre, out var bodyRot, out double rBody, out double maxElev))
                return;
            // Intersect mouse ray with the orbital plane passing through body centre, tilted by _placeInclination around body X axis.
            var incRot = Quaternion<double>.CreateFromAxisAngle(Vector3D<double>.UnitX, _placeInclination * (Math.PI / 180.0));
            var planeRot = Quaternion<double>.Normalize(bodyRot * incRot);
            var planeNormal = Vector3D.Normalize(Vector3D.Transform(Vector3D<double>.UnitY, planeRot));
            double denom = Vector3D.Dot(planeNormal, dir.ToDouble());
            if (Math.Abs(denom) < 1e-4) return;
            double t = Vector3D.Dot(centre - origin, planeNormal) / denom;
            if (t <= 0.0) return;
            var hit = origin + dir.ToDouble() * t;
            var fromCentre = hit - centre;
            double hitDist = fromCentre.Length;
            if (hitDist < rBody * 0.25) return;

            // Mouse radial distance drives altitude (unless overridden tightly), clamped above 10 m over radius.
            double alt = Math.Max(10.0, Math.Round(hitDist - rBody, 1));
            var localDir = Vector3D.Normalize(Vector3D.Transform(fromCentre, Quaternion<double>.Conjugate(bodyRot)));
            var (lat, lon) = Asswipe.Shared.Data.Space.SolarSystem.Coordinates(localDir);
            double round = _levelStamps.RoundSpeed(body, alt);
            if (round <= 0.0) return;
            // Compute local east & north velocity components tangent to the tilted orbital plane.
            var localPlaneNorm = Vector3D.Transform(Vector3D<double>.UnitY, incRot);
            var progradeLocal = Vector3D.Cross(localPlaneNorm, localDir);
            progradeLocal = progradeLocal.Length > 1e-9 ? Vector3D.Normalize(progradeLocal) : Vector3D<double>.UnitX;
            var eastLocal = Vector3D.Cross(Vector3D<double>.UnitY, localDir);
            eastLocal = eastLocal.Length > 1e-9 ? Vector3D.Normalize(eastLocal) : Vector3D<double>.UnitX;
            var northLocal = Vector3D.Cross(localDir, eastLocal);
            var vel = new Vector3(
                MathF.Round((float)(Vector3D.Dot(progradeLocal, eastLocal) * round), 3),
                0f,
                MathF.Round((float)(Vector3D.Dot(progradeLocal, northLocal) * round), 3));

            var spec = new LevelStampComponent
            {
                Level = _stampTemplate,
                On = body,
                Latitude = Math.Round(lat, 6),
                Longitude = Math.Round(lon, 6),
                Height = alt,
                Velocity = vel
            };
            bool hasDet = _levelStamps.TryOrbitDetails(spec, new TransformComponent(), 96, _placePreviewPath,
                out int slot, out var at, out var turn, out var hull, out double low, out _, out _, out _, out _, out _, out var peri, out var apo, out var velW, out bool crashes);
            var ships = Core.SystemRegistry.GetSystem<ShipSystem>();
            if (slot != 0 && ships != null && ships.Between(slot, 0, out var pose))
            {
                (at, turn) = (pose.Of(at), Quaternion.Normalize(pose.TurnFloat * turn));
                for (int i = 0; i < _placePreviewPath.Count; i++) _placePreviewPath[i] = pose.Of(_placePreviewPath[i]);
                peri = pose.Of(peri);
                apo = pose.Of(apo);
                velW = Vector3D.Transform(velW, pose.Turn);
            }
            (_placeStampSpec, _placePreviewAt, _placePreviewTurn, _placePreviewHull, _placePreviewValid, _placePreviewClear, _placePreviewPeri, _placePreviewApo, _placePreviewVelWorld) =
                (spec, at, turn, hull, hasDet, hasDet && !crashes, peri, apo, velW);
            _placePreviewError = crashes ? $"Orbit hits {body} (Pe {StampForm.Metres(low)} < ground {StampForm.Metres(maxElev)})" : string.Empty;

            if (click)
            {
                if (!hasDet || crashes) { SetStatus(_placePreviewError.Length > 0 ? _placePreviewError : "Invalid orbit."); return; }
                var entry = _doc.Add("LevelStamp");
                SetName(entry, UniqueName(_stampTemplate.ToLowerInvariant()));
                Proto.Edit(entry, (ref LevelStampComponent s) => s = spec);
                Added(entry);
                SetStatus($"Stamped {_stampTemplate} into orbit round {body} (h={alt:0.#} m, v={round:0.#} m/s).");
                if (!shift) BeginPlaceTool(MapPlaceTool.None, say: false);
            }
            return;
        }

        if (ActivePlaceTool == MapPlaceTool.PlanetSpawn)
        {
            if (!TryPlaceRay(origin, dir, out string body, out double lat, out double lon, out _, out _))
                return;
            var spec = new SpawnPointComponent
            {
                Kind = SpawnKind.Player,
                On = body,
                Latitude = Math.Round(lat, 6),
                Longitude = Math.Round(lon, 6),
                Height = 0.0,
                Heading = _placeHeading
            };
            if (!_bodies.TrySurfacePose(body, spec.Latitude, spec.Longitude, 0.0, spec.Heading, out int slot, out var at, out var turn, openIfNeeded: false))
                return;
            var ships = Core.SystemRegistry.GetSystem<ShipSystem>();
            if (slot != 0 && ships != null && ships.Between(slot, 0, out var pose)) (at, turn) = (pose.Of(at), Quaternion.Normalize(pose.TurnFloat * turn));
            (_placeSpawnSpec, _placePreviewAt, _placePreviewTurn, _placePreviewValid, _placePreviewClear) = (spec, at, turn, true, true);
            string? wrong = Warn(body, lat, lon, 1.0, at);

            if (click)
            {
                var entry = _doc.Add("PlayerSpawn");
                SetName(entry, UniqueName("spawn"));
                Proto.Edit(entry, (ref SpawnPointComponent s) => s = spec);
                Added(entry);
                SetStatus($"Placed PlayerSpawn on {body} ({spec.Latitude:0.##}, {spec.Longitude:0.##}, h=0 m).{(wrong != null ? $" Careful: {wrong}." : "")}");
                if (!shift) BeginPlaceTool(MapPlaceTool.None, say: false);
            }
            return;
        }

        if (ActivePlaceTool == MapPlaceTool.DrawRoad)
        {
            bool onPlanet = TryPlaceRay(origin, dir, out string body, out double lat, out double lon, out var hitPos, out var hitUp);
            if (!onPlanet)
            {
                if (!_surface.TryAlong(origin, dir, 0.0, out var spot)) return;
                hitPos = spot.At;
                hitUp = spot.Turn;
                body = string.Empty;
            }
            (_placePreviewAt, _placePreviewTurn, _placePreviewValid, _placePreviewClear) = (hitPos, hitUp, true, true);
            if (onPlanet) Warn(body, lat, lon, 4.0, hitPos);

            if (click)
                AddRoadPoint(body, lat, lon, hitPos);
        }
    }

    // =====================================================================================================
    // Semi-Procedural Settlement & Road Authoring Helpers
    // =====================================================================================================

    private void AddRoadPoint(string body, double lat, double lon, Vector3D<double> worldPos)
    {
        MapEntity? settle = Selected is { } sel && _selKind == MapObjectKind.Settlement ? sel : null;
        if (settle == null)
        {
            settle = _doc.Add("MapSettlement");
            SetName(settle, UniqueName("town"));
            Proto.Edit(settle, (ref SettlementComponent s) =>
            {
                s.On = body;
                s.Style = SettlementStyle.Town;
                s.RoadClass = SettlementRoadClass.Cobble;
                s.RoadWidth = 6.5f;
                s.Density = 0.80f;
                s.AutoRoute = true;
            });
            Select(settle.Uid);
        }

        var comp = Proto.Get<SettlementComponent>(settle);
        var nodes = comp.Nodes != null ? new List<SettlementNode>(comp.Nodes) : new List<SettlementNode>();
        var edges = comp.Edges != null ? new List<SettlementEdge>(comp.Edges) : new List<SettlementEdge>();

        // Snap to existing node within 8 m to branch or close a city block loop!
        int targetId = -1;
        foreach (var n in nodes)
        {
            Vector3D<double> np = NodeWorldPos(comp, n);
            if ((np - worldPos).Length < 8.5) { targetId = n.Id; break; }
        }
        if (targetId < 0)
        {
            targetId = nodes.Count == 0 ? 1 : nodes.Max(n => n.Id) + 1;
            nodes.Add(new SettlementNode
            {
                Id = targetId,
                Latitude = Math.Round(lat, 6),
                Longitude = Math.Round(lon, 6),
                X = (float)Math.Round(worldPos.X, 2),
                Z = (float)Math.Round(worldPos.Z, 2)
            });
        }
        if (_roadLastNodeId >= 0 && _roadLastNodeId != targetId &&
            !edges.Any(e => (e.A == _roadLastNodeId && e.B == targetId) || (e.A == targetId && e.B == _roadLastNodeId)))
        {
            edges.Add(new SettlementEdge { A = _roadLastNodeId, B = targetId });
        }
        _roadLastNodeId = targetId;
        Proto.Edit(settle, (ref SettlementComponent s) =>
        {
            s.Nodes = nodes;
            s.Edges = edges;
        });
        Edited();
        BuildProps();
        SetStatus($"Road node #{targetId} ({nodes.Count} nodes, {edges.Count} roads). Click next point or RMB for new branch.");
    }

    /// <summary>Stamps a 5-node starter crossroads village/town at the current camera look point (or nearest dry land on the planet).</summary>
    public bool CreateStarterSettlement(SettlementStyle style = SettlementStyle.Town)
    {
        string body = string.Empty;
        double centerLat = 0.0, centerLon = 0.0;
        Vector3D<double> centerWorld = _view.Focus;

        // Try camera center ray against planet first, otherwise fall back to the home planet.
        Vector3D<double> candidateWorld = centerWorld;
        if (EditorViewport.TryRay(new Vector2(Input.FramebufferSize.X, Input.FramebufferSize.Y) * 0.5f, out var ro, out var rd)
            && _bodies.TryRayBody(ro, rd, out string hitB, out double hLat, out double hLon, out var hPos, out _, landableOnly: true))
        {
            (body, centerLat, centerLon, centerWorld, candidateWorld) = (hitB, hLat, hLon, hPos, hPos);
        }
        else if (_bodies.TryPlanet(0, out string home, out _))
        {
            body = home;
            candidateWorld = _view.Focus;
        }

        // Always validate that a planet starter settlement lands on a dry, gentle meadow (never underwater or on a sheer cliff!).
        if (body.Length > 0)
        {
            var planet = _bodies.PlanetOf(body);
            if (planet != Entity.Null && planet.Has<Asswipe.Shared.Components.Planet.PlanetComponent>())
            {
                var pComp = planet.Get<Asswipe.Shared.Components.Planet.PlanetComponent>();
                var gSys = Core.SystemRegistry.GetSystem<Asswipe.Shared.Systems.Ground.GroundSystem>();
                var g = gSys.Soon(pComp);
                var pTr = planet.Get<TransformComponent>();
                var frame = new Asswipe.Shared.Data.Ground.PlanetFrame(pTr.Position, pTr.Rotation);
                double sea = g != null && g.Climate.HasWater ? g.SeaLevelMeters : -1000.0;
                double maxOkElev = g != null
                    ? Math.Max(sea + Math.Max(24.0, pComp.MaxElevationInMeters * 0.14), pComp.MaxElevationInMeters * 0.68)
                    : pComp.MaxElevationInMeters * 0.68;

                bool IsGoodTownSite(Vector3D<double> dir)
                {
                    if (g == null) return true;
                    double h0 = g.Underfoot(dir);
                    if (h0 < sea + 5.0 || h0 > maxOkElev) return false;
                    var refAx = Math.Abs(dir.Y) < 0.9 ? Vector3D<double>.UnitY : Vector3D<double>.UnitX;
                    var tU = Vector3D.Normalize(Vector3D.Cross(refAx, dir));
                    var tV = Vector3D.Cross(dir, tU);
                    double ang = 42.0 / g.Radius;
                    double h1 = g.Underfoot(Vector3D.Normalize(dir + tU * ang));
                    double h2 = g.Underfoot(Vector3D.Normalize(dir - tU * ang));
                    double h3 = g.Underfoot(Vector3D.Normalize(dir + tV * ang));
                    double h4 = g.Underfoot(Vector3D.Normalize(dir - tV * ang));
                    if (h1 < sea + 3.0 || h2 < sea + 3.0 || h3 < sea + 3.0 || h4 < sea + 3.0) return false;
                    double maxDrop = Math.Max(Math.Max(Math.Abs(h1 - h0), Math.Abs(h2 - h0)), Math.Max(Math.Abs(h3 - h0), Math.Abs(h4 - h0)));
                    return maxDrop / 42.0 < 0.24;
                }

                var baseDir = Vector3D.Normalize(frame.In(candidateWorld));
                if (g != null && !IsGoodTownSite(baseDir))
                {
                    // Prefer searching around the map's local zenith (near world origin, upright & sunlit) first, then around the click point.
                    var localZenith = Vector3D.Normalize(frame.In(Vector3D<double>.Zero));
                    var searchSeeds = new[] { localZenith, baseDir };
                    bool foundDry = false;
                    double outerStep = Math.Max(85.0, g.Radius * 0.008);
                    foreach (var seedDir in searchSeeds)
                    {
                        if (IsGoodTownSite(seedDir)) { baseDir = seedDir; foundDry = true; break; }
                        var refAx = Math.Abs(seedDir.Y) < 0.9 ? Vector3D<double>.UnitY : Vector3D<double>.UnitX;
                        var tU = Vector3D.Normalize(Vector3D.Cross(refAx, seedDir));
                        var tV = Vector3D.Cross(seedDir, tU);
                        for (int ring = 1; ring <= 70 && !foundDry; ring++)
                        {
                            double distM = ring <= 20 ? ring * 30.0 : 600.0 + (ring - 20) * outerStep;
                            double ang = distM / g.Radius;
                            if (ang > Math.PI * 0.65) break;
                            for (int s = 0; s < 24; s++)
                            {
                                double a = s * Math.Tau / 24.0;
                                var cand = Vector3D.Normalize(seedDir * Math.Cos(ang) + (tU * Math.Cos(a) + tV * Math.Sin(a)) * Math.Sin(ang));
                                if (IsGoodTownSite(cand))
                                {
                                    baseDir = cand;
                                    foundDry = true;
                                    break;
                                }
                            }
                        }
                        if (foundDry) break;
                    }
                }
                (centerLat, centerLon) = Asswipe.Shared.Data.Space.SolarSystem.Coordinates(baseDir);
                double r = g != null ? g.Radius + g.Underfoot(baseDir) : pComp.Radius;
                centerWorld = frame.Out(baseDir * r);
            }
        }

        var entry = _doc.Add("MapSettlement");
        SetName(entry, UniqueName(style.ToString().ToLowerInvariant()));
        var nodes = new List<SettlementNode>();
        var edges = new List<SettlementEdge>();

        double rMeters = body.Length > 0 && _bodies.TryBodyPoseInSpace0(body, out _, out _, out double rb, out _) ? Math.Max(500.0, rb) : 3000.0;
        double cosLat = Math.Max(0.25, Math.Cos(centerLat * Math.PI / 180.0));
        double dLat(double meters) => (meters / rMeters) * (180.0 / Math.PI);
        double dLon(double meters) => (meters / (rMeters * cosLat)) * (180.0 / Math.PI);

        // Classic 5-node cross + side loop starter town (~90m x 75m)
        (double northM, double eastM)[] offsets =
        {
            (0, 0),       // 1: Central Town Square Hub
            (0, 48),      // 2: East Main Street
            (0, -44),     // 3: West Main Street
            (40, 6),      // 4: North Market Lane
            (-36, -4),    // 5: South Harbor / Village Lane
            (38, 46)      // 6: Northeast Corner Block Loop!
        };
        for (int i = 0; i < offsets.Length; i++)
        {
            nodes.Add(new SettlementNode
            {
                Id = i + 1,
                Latitude = Math.Round(Math.Clamp(centerLat + dLat(offsets[i].northM), -89.0, 89.0), 6),
                Longitude = Math.Round(Math.IEEERemainder(centerLon + dLon(offsets[i].eastM), 360.0), 6),
                X = (float)Math.Round(centerWorld.X + offsets[i].eastM, 2),
                Z = (float)Math.Round(centerWorld.Z + offsets[i].northM, 2)
            });
        }
        edges.Add(new SettlementEdge { A = 1, B = 2 });
        edges.Add(new SettlementEdge { A = 1, B = 3 });
        edges.Add(new SettlementEdge { A = 1, B = 4 });
        edges.Add(new SettlementEdge { A = 1, B = 5 });
        edges.Add(new SettlementEdge { A = 2, B = 6 });
        edges.Add(new SettlementEdge { A = 4, B = 6 });

        Proto.Edit(entry, (ref SettlementComponent s) =>
        {
            s.On = body;
            s.Style = style;
            s.RoadClass = style == SettlementStyle.Village ? SettlementRoadClass.Dirt
                : style == SettlementStyle.Town ? SettlementRoadClass.Cobble : SettlementRoadClass.Asphalt;
            s.RoadWidth = style == SettlementStyle.Village ? 5.5f : style == SettlementStyle.Town ? 6.8f : 9.0f;
            s.Density = 0.82f;
            s.Seed = (int)(DateTime.UtcNow.Ticks & 0xFFFF);
            s.AutoRoute = true;
            s.Nodes = nodes;
            s.Edges = edges;
            s.Overrides = new List<SettlementLotOverride>();
        });
        Added(entry);
        _view.PreciseFocus = centerWorld;
        _view.Distance = 72f;
        _view.Pitch = 0.58f;
        _view.Yaw = 0.45f;
        SetStatus($"Generated starter {style} on {(body.Length > 0 ? body : "flat map")} ({edges.Count} roads). Click any building to Cycle/Clear or Extend Road.");
        return true;
    }

    private void ReseedSettlement()
    {
        if (Selected is not { } e || _selKind != MapObjectKind.Settlement) return;
        Proto.Edit(e, (ref SettlementComponent s) => s.Seed = (s.Seed * 1664525 + 1013904223) & 0x7FFFF);
        Edited();
        BuildProps();
        SetStatus("Re-seeded settlement (anchored/swapped lots preserved).");
    }

    private void CycleSelectedLot()
    {
        if (Selected is not { } e || _selKind != MapObjectKind.Settlement) return;
        if (string.IsNullOrEmpty(_selectedLotKey)) { SetStatus("Click a building in the settlement first to pick a lot."); return; }
        var kit = Proto.EnumeratePrototypes<SettlementBuildingPrototype>().Select(b => b.ID).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        if (kit.Count == 0) return;
        int cur = kit.FindIndex(id => id.Equals(_selectedLotBuilding, StringComparison.OrdinalIgnoreCase));
        string next = kit[(cur + 1) % kit.Count];
        SetSelectedLotOverride(SettlementLotAction.Swap, next);
    }

    private void SetSelectedLotOverride(SettlementLotAction action, string buildingId)
    {
        if (Selected is not { } e || _selKind != MapObjectKind.Settlement) return;
        if (string.IsNullOrEmpty(_selectedLotKey)) { SetStatus("Click a building in the settlement first to pick a lot."); return; }
        var comp = Proto.Get<SettlementComponent>(e);
        var overrides = comp.Overrides != null ? new List<SettlementLotOverride>(comp.Overrides) : new List<SettlementLotOverride>();
        overrides.RemoveAll(o => string.Equals(o.LotKey, _selectedLotKey, StringComparison.OrdinalIgnoreCase));
        if (action != SettlementLotAction.Auto)
            overrides.Add(new SettlementLotOverride { LotKey = _selectedLotKey, Action = action, BuildingId = buildingId });
        Proto.Edit(e, (ref SettlementComponent s) => s.Overrides = overrides);
        _selectedLotBuilding = buildingId;
        _selectedLotAnchored = action != SettlementLotAction.Auto;
        Edited();
        BuildProps();
        SetStatus(action == SettlementLotAction.Auto ? $"Reset lot {_selectedLotKey} to procedural auto-pick."
            : action == SettlementLotAction.Clear ? $"Cleared lot {_selectedLotKey} (stays open)."
            : $"Anchored lot {_selectedLotKey} -> {buildingId}.");
    }

    /// <summary>The design of the house that stands on the picked lot.</summary>
    private string PickedHouse() => TryPickedLot(out var lot) ? lot.BuildingId : string.Empty;

    private bool TryPickedLot(out SettlementPlanner.BuildingLot lot)
    {
        lot = default;
        if (Selected is not { } e || _selKind != MapObjectKind.Settlement) return false;
        var town = _patch.EntityOf(e.Uid);
        if (town == Entity.Null || !_settlements.TryGetPlan(town, out var plan)) return false;
        int at = plan.Buildings.FindIndex(b => b.LotKey == _selectedLotKey);
        if (at < 0) return false;
        lot = plan.Buildings[at];
        return true;
    }

    /// <summary>All of a house, seen from its street and a little from the side.</summary>
    private MapGlobeCamera.Look FrontOf(in SettlementPlanner.BuildingLot lot)
    {
        var focus = lot.Position + Vector3.Transform(new Vector3(0f, lot.Height * 0.45f, 0f), lot.Rotation).ToDouble();
        var level = _globe.Over ? _globe.Globe.Level(focus) : Quaternion<double>.Identity;
        var toEye = Vector3D.Transform(Vector3.Transform(new Vector3(0.45f, 0f, 1f), lot.Rotation).ToDouble(), Quaternion<double>.Conjugate(level));
        return new(focus, MathF.Max(lot.Footprint.X, lot.Height) * 2f, (float)Math.Atan2(toEye.X, toEye.Z), 0.22f);
    }

    private void EditHouse()
    {
        if (!Houses.Edit(PickedHouse())) { SetStatus("Click a house in a town first."); return; }
        BuildProps();
        FocusSelection();
        SetStatus($"Editing {Houses.Id}: every house of this design changes. \"Own design\" gives this house one of its own.");
    }

    /// <summary>Gives the picked house a design of its own, so that editing it leaves the others alone.</summary>
    private void OwnHouse()
    {
        string id = Houses.Copy(PickedHouse());
        if (id.Length == 0) { SetStatus("Click a house in a town first."); return; }
        SetSelectedLotOverride(SettlementLotAction.Swap, id);
        Houses.Edit(id);
        BuildProps();
        SetStatus($"This house now has its own design, {id}. Other houses stay as they are.");
    }

    /// <summary>Puts a plain house where the picked one stands, to design a building from the ground up.</summary>
    private void NewBuilding()
    {
        if (!TryPickedLot(out _)) { SetStatus("Click a house in a town first: the new building takes its place."); return; }
        string id = Houses.New();
        SetSelectedLotOverride(SettlementLotAction.Swap, id);
        Houses.Edit(id);
        BuildProps();
        SetStatus($"{id} is a plain house to begin with. \"Start over as\" makes it a tower, a church or anything else that towns have.");
    }

    private void ChangeHouse(string said)
    {
        Edited();
        BuildProps();
        SetStatus(said);
    }

    private void PopLastRoadNode()
    {
        if (Selected is not { } e || _selKind != MapObjectKind.Settlement) return;
        var comp = Proto.Get<SettlementComponent>(e);
        if (comp.Nodes == null || comp.Nodes.Count == 0) return;
        var nodes = new List<SettlementNode>(comp.Nodes);
        var edges = comp.Edges != null ? new List<SettlementEdge>(comp.Edges) : new List<SettlementEdge>();
        int lastId = nodes[^1].Id;
        nodes.RemoveAt(nodes.Count - 1);
        edges.RemoveAll(ed => ed.A == lastId || ed.B == lastId);
        if (_roadLastNodeId == lastId) _roadLastNodeId = nodes.Count > 0 ? nodes[^1].Id : -1;
        Proto.Edit(e, (ref SettlementComponent s) =>
        {
            s.Nodes = nodes;
            s.Edges = edges;
        });
        Edited();
        BuildProps();
        SetStatus($"Removed road node #{lastId}.");
    }

    internal string SettlementSummary(MapEntity e)
    {
        var live = _patch.EntityOf(e.Uid);
        if (live != Entity.Null && _settlements.TryGetPlan(live, out var plan))
            return $"{plan.Buildings.Count} bldgs, {plan.Squares.Count} sq, {plan.Alleyways.Count} alleys";
        return "building...";
    }

    internal string SelectedLotSummary() =>
        string.IsNullOrEmpty(_selectedLotKey) ? "(click a building)" : $"{_selectedLotKey}: {_selectedLotBuilding}{(_selectedLotAnchored ? " [PIN]" : "")}";

    private Vector3D<double> NodeWorldPos(in SettlementComponent comp, SettlementNode n)
    {
        if (!string.IsNullOrWhiteSpace(comp.On) && _bodies.TrySurfacePose(comp.On, n.Latitude, n.Longitude, 0.0, 0f, out _, out var at, out _, openIfNeeded: false))
            return at;
        return new Vector3D<double>(n.X, 0.0, n.Z);
    }

    internal void DrawSettlementOverlay(OverlayPen pen, MapEntity e, bool selected)
    {
        var comp = Proto.Get<SettlementComponent>(e);
        var live = _patch.EntityOf(e.Uid);
        if (live == Entity.Null || !_settlements.TryGetPlan(live, out var plan)) return;

        // Draw settlement marker from Planet view
        if (ShowOrbits && !(_globe.Over && _globe.Globe.Hides(EyePosition, TownAt(e))))
            pen.Point(TownAt(e), selected ? new Vector4(1f, 1f, 1f, 1f) : new Vector4(1f, 0.78f, 0.25f, 0.9f), selected ? 14f : 10f);

        if (!selected && ActivePlaceTool != MapPlaceTool.DrawRoad) return;

        var roadLineCol = new Vector4(1.0f, 0.82f, 0.28f, 0.9f);
        var nodeCol = new Vector4(0.35f, 0.95f, 1.0f, 1.0f);
        // While it is dragged the town itself waits; where its roads will be goes along.
        if (selected && (_dragging || Gizmo.Dragging))
        {
            foreach (var edge in comp.Edges ?? new())
                if (comp.Nodes.Find(n => n.Id == edge.A) is { } a && comp.Nodes.Find(n => n.Id == edge.B) is { } b)
                    pen.Line(NodeWorldPos(comp, a), NodeWorldPos(comp, b), roadLineCol, 2.4f);
            foreach (var node in comp.Nodes) pen.Point(NodeWorldPos(comp, node), nodeCol, 10f);
            return;
        }
        foreach (var r in plan.Roads)
        {
            for (int i = 1; i < r.Stations.Count; i++)
                pen.Line(r.Stations[i - 1].Position + (r.Stations[i - 1].Up * 0.4f).ToDouble(),
                    r.Stations[i].Position + (r.Stations[i].Up * 0.4f).ToDouble(), roadLineCol, 2.4f);
        }
        foreach (var hub in plan.Hubs)
            pen.Point(hub.Position + (Vector3.Transform(Vector3.UnitY, hub.Rotation) * 0.5f).ToDouble(), nodeCol, 10f);

        // Highlight the picked building lot (and show anchored lots with subtle green outline)
        foreach (var lot in plan.Buildings)
        {
            bool isPicked = selected && string.Equals(lot.LotKey, _selectedLotKey, StringComparison.OrdinalIgnoreCase);
            if (!isPicked && !lot.Anchored) continue;
            var col = isPicked ? new Vector4(1f, 1f, 1f, 1f) : new Vector4(0.35f, 1f, 0.55f, 0.85f);
            var hull = new Asswipe.Shared.Data.Space.ShipHull(new Vector3(0f, lot.Height * 0.5f, 0f), new Vector3(lot.Footprint.X * 0.52f, lot.Height * 0.52f, lot.Footprint.Y * 0.52f));
            StampOutlineSystem.DrawBox(pen, lot.Position, lot.Rotation, hull, col, isPicked ? 2.6f : 1.6f);
        }
    }

    internal void DrawPlacementPreview(OverlayPen pen)
    {
        if (ActivePlaceTool == MapPlaceTool.None || !_placePreviewValid) return;
        var good = new Vector4(0.35f, 1.0f, 0.55f, 0.95f);
        var bad = new Vector4(1.0f, 0.32f, 0.28f, 0.95f);
        var color = _placePreviewClear ? good : bad;

        if (ActivePlaceTool == MapPlaceTool.DrawRoad)
        {
            pen.Point(_placePreviewAt, color, 12f);
            if (Selected is { } sel && _selKind == MapObjectKind.Settlement && _roadLastNodeId >= 0)
            {
                var comp = Proto.Get<SettlementComponent>(sel);
                var prevNode = comp.Nodes?.FirstOrDefault(n => n.Id == _roadLastNodeId);
                if (prevNode != null)
                {
                    var from = NodeWorldPos(comp, prevNode);
                    pen.Line(from, _placePreviewAt, new Vector4(1f, 0.85f, 0.25f, 0.95f), 3f);
                }
            }
            return;
        }

        if (ActivePlaceTool == MapPlaceTool.PlanetSpawn)
        {
            Vector3 up = Vector3.Transform(Vector3.UnitY, _placePreviewTurn);
            Vector3 fwd = Vector3.Transform(Vector3.UnitZ, _placePreviewTurn);
            float s = MathF.Max(2f, _view.Distance * 0.02f);
            pen.Line(_placePreviewAt, _placePreviewAt + (up * s).ToDouble(), color, 3f);
            pen.Arrow(_placePreviewAt + (up * (s * 0.1f)).ToDouble(), _placePreviewAt + (up * (s * 0.1f) + fwd * (s * 0.8f)).ToDouble(), color, 2.5f, s * 0.2f);
            pen.Point(_placePreviewAt, color, 12f);
            return;
        }

        StampOutlineSystem.DrawBox(pen, _placePreviewAt, _placePreviewTurn, _placePreviewHull, color, 2.4f);
        pen.Point(_placePreviewAt, color, 11f);
        if (ActivePlaceTool == MapPlaceTool.OrbitStamp)
        {
            for (int i = 1; i < _placePreviewPath.Count; i++)
                pen.Line(_placePreviewPath[i - 1], _placePreviewPath[i], color, 2.2f);
            if (_placePreviewVelWorld.LengthSquared > 1e-6)
            {
                var velDir = Vector3D.Normalize(_placePreviewVelWorld);
                double len = Math.Max(40.0, _view.Distance * 0.09);
                pen.Arrow(_placePreviewAt, _placePreviewAt + velDir * len, new Vector4(1f, 0.8f, 0.2f, 0.95f), 2.5f, (float)(len * 0.2));
            }
        }
    }

    /// <summary>Computes the 3D velocity maneuver handle endpoints for the currently selected orbiting stamp.</summary>
    internal bool TryOrbitVelocityHandle(out Vector3D<double> from, out Vector3D<double> tip, out bool hot)
    {
        (from, tip, hot) = (default, default, _velHandleHover || _velHandleDrag);
        if (Selected is not { } e || _selKind != MapObjectKind.Stamp) return false;
        if (!_stamps.TryWhere(e, out from, out _, out _) || !_stamps.TryTelemetry(e, out var tel) || !tel.Moves) return false;
        if (tel.VelocityWorld.LengthSquared < 1e-6) return false;
        double round = _levelStamps.RoundSpeed(tel.Body, Proto.Get<LevelStampComponent>(e).Height);
        double refSpeed = round > 1.0 ? round : Math.Max(10.0, tel.SpeedMetersPerSec);
        double baseLen = Math.Max(12.0, Gizmo.WorldSize(from, EyePosition) * 1.45);
        double len = baseLen * Math.Clamp(tel.SpeedMetersPerSec / refSpeed, 0.35, 3.0);
        tip = from + Vector3D.Normalize(tel.VelocityWorld) * len;
        return true;
    }

    private bool UpdateVelHandle()
    {
        if (!_velHandleDrag)
        {
            _velHandleHover = false;
            if (!TryOrbitVelocityHandle(out _, out var tip, out _)) return false;
            if (!EditorViewport.TryProject(tip, out var screen)) return false;
            _velHandleHover = Vector2.Distance(Input.MousePosition, screen) <= 14f;
            if (_velHandleHover && Input.IsMouseButtonPressed(MouseButton.Left) && Selected is { } e && _stamps.TryWhere(e, out var at, out _, out _) && _stamps.TryTelemetry(e, out var tel))
            {
                _velHandleDrag = true;
                _velDragPlaneOrigin = at;
                _velDragPlaneNormal = Vector3.Normalize((EyePosition - at).ToFloat());
                double round = _levelStamps.RoundSpeed(tel.Body, Proto.Get<LevelStampComponent>(e).Height);
                double refSpeed = round > 1.0 ? round : Math.Max(10.0, tel.SpeedMetersPerSec);
                double baseLen = Math.Max(12.0, Gizmo.WorldSize(at, EyePosition) * 1.45);
                _velDragScale = refSpeed / baseLen;
                return true;
            }
            return _velHandleHover;
        }

        if (!Input.IsMouseButtonDown(MouseButton.Left) || Selected is not { } sel || _selKind != MapObjectKind.Stamp)
        {
            _velHandleDrag = false;
            return false;
        }
        if (EditorViewport.TryMouseRay(out var ro, out var rd))
        {
            double denom = Vector3.Dot(_velDragPlaneNormal, rd);
            if (Math.Abs(denom) > 1e-5)
            {
                double t = Vector3D.Dot(_velDragPlaneOrigin - ro, _velDragPlaneNormal.ToDouble()) / denom;
                if (t > 0.0)
                {
                    var hit = ro + rd.ToDouble() * t;
                    var delta = hit - _velDragPlaneOrigin;
                    var velWorld = delta * _velDragScale;
                    if (_stamps.SetVelocityWorld(sel, velWorld))
                    {
                        Edited();
                        BuildProps();
                    }
                }
            }
        }
        return true;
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
