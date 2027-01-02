using Asswipe.Shared.Editor;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Graphics.Procedural;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Maps;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Interaction;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;
using Asswipe.Shared.Weapons.InternalSim;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Dedicated 3D Arms Workshop ("ArmsWorkshop"):
/// Accessible from EditorHub ("Arms Workshop") OR diegetically in-world by Alt-clicking a <see cref="WorkbenchStationComponent"/>
/// (stations with <c>DefaultTab == "Armor"</c> open <see cref="ArmorWorkshopSystem"/> instead).
/// Spawns modular static/skeletal weapon parts, runs the live multi-plane 2D internal rigid-body/spring/gas solver
/// via <see cref="InternalSimSolver"/>, supports X-Ray outer-casing cutaway with solid internals, procedural Hooke coil springs,
/// Shell-Glue Spine shroud, slow-mo/single-tick debugger, and YAML Prototype / Map Stamp saving.
/// </summary>
public sealed class WorkbenchSystem : EntitySystem
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private SinglePlayerSystem _singlePlayer = default!;
    [Dependency] private WeaponRigSystem _rigs = default!;
    [Dependency] private FirearmXraySystem _xray = default!;
    [Dependency] private EntityIconSystem _icons = default!;
    [Dependency] private MapBrushSystem _brushes = default!;
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public const string ScreenId = "ArmsWorkshop";

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -57;

    private sealed class SpineNode
    {
        public Vector3 Position;
        public Vector3 Scale = Vector3.One;
    }

    private sealed class PlacedWeaponPart
    {
        public string Label = string.Empty;
        public string PartType = string.Empty;
        public string MeshPath = string.Empty;
        public Vector3 Position;
        public Quaternion Rotation = Quaternion.Identity;
        public Vector3 Scale = Vector3.One;
        public Entity Live = Entity.Null;

        public PlacedWeaponPart WithoutLive()
        {
            var copy = (PlacedWeaponPart)MemberwiseClone();
            copy.Live = Entity.Null;
            return copy;
        }
    }

    // Canonical Receiver snap-socket markers (5-part silhouette contract: Receiver, Barrel, Sight, Stock, Grip)
    private static readonly (string SlotType, Vector3 LocalMarker)[] CanonicalSockets =
    [
        ("Barrel", new Vector3(0f, 0.048f,  0.140f)),
        ("Sight",  new Vector3(0f, 0.095f, -0.015f)),
        ("Stock",  new Vector3(0f, 0.035f, -0.150f)),
        ("Grip",   new Vector3(0f, 0.000f, -0.080f))
    ];

    // Architectural Note: Most firearms/weapons are composed of multiple rigid static meshes
    // (receivers, barrels, magazines, bolts, slides, hammers, triggers, pins, gas tubes, etc.),
    // with skeletal meshes reserved only for parts that need physical bending/deformation (e.g. slings, flexible belts, leaf springs).
    private static readonly (string Label, string Archetype, string PartType, string Faction, string MeshPath)[] WeaponPartPalette =
    [
        // --- Separated Classic Receivers, Frames, Barrels & Furniture (Static Rigid Meshes) ---
        ("M16 Upper Rec.",     "Rifle",    "Receiver", "Standard", "Assets/Models/Weapons/M16/parts_obj/UpperReceiver.obj"),
        ("M16 Lower Rec.",     "Rifle",    "Receiver", "Standard", "Assets/Models/Weapons/M16/parts_obj/LowerReceiver.obj"),
        ("M16 Rifled Barrel",  "Rifle",    "Barrel",   "Standard", "Assets/Models/Weapons/M16/parts_obj/Barrel.obj"),
        ("M16 Handguard",      "Rifle",    "Barrel",   "Standard", "Assets/Models/Weapons/M16/parts_obj/Handguard.obj"),
        ("M16 Rear Sight",     "Rifle",    "Sight",    "Standard", "Assets/Models/Weapons/M16/parts_obj/RearSight.obj"),
        ("M16 Buttstock",      "Rifle",    "Stock",    "Standard", "Assets/Models/Weapons/M16/parts_obj/Buttstock.obj"),
        ("M16 Pistol Grip",    "Rifle",    "Grip",     "Standard", "Assets/Models/Weapons/M16/parts_obj/PistolGrip.obj"),
        ("1911 Frame",         "Pistol",   "Receiver", "Standard", "Assets/Models/Weapons/M1911/parts_obj/Frame.obj"),
        ("1911 Barrel",        "Pistol",   "Barrel",   "Standard", "Assets/Models/Weapons/M1911/parts_obj/Barrel.obj"),
        ("1911 Grip Panels",   "Pistol",   "Grip",     "Standard", "Assets/Models/Weapons/M1911/parts_obj/Grips.obj"),

        // --- Detachable Magazines (Separate from Receivers!) ---
        ("Rifle Mag 30rd",     "Rifle",    "Mag",      "Standard", "Assets/Models/Weapons/Placeholders/m16_magazine.glb"),
        ("Pistol Mag 7rd",     "Pistol",   "Mag",      "Standard", "Assets/Models/Weapons/Placeholders/m1911_magazine.glb"),
        ("Open Mag Body",      "Rifle",    "Mag",      "Standard", "Assets/Models/Weapons/M16/parts_obj/MagazineBody.obj"),
        ("Mag Follower",       "Rifle",    "Mag",      "Standard", "Assets/Models/Weapons/M16/parts_obj/MagazineFollower.obj"),
        ("1911 Mag Tube",      "Pistol",   "Mag",      "Standard", "Assets/Models/Weapons/M1911/parts_obj/MagazineTube.obj"),

        // --- Separated Standalone Internal Mechanism Parts (Freely Kitbashable!) ---
        ("Bolt Carrier",       "Rifle",    "Internal", "Standard", "Assets/Models/Weapons/M16/parts_obj/BoltCarrier.obj"),
        ("Charging Handle",    "Rifle",    "Internal", "Standard", "Assets/Models/Weapons/M16/parts_obj/ChargingHandle.obj"),
        ("Rifle Hammer",       "Rifle",    "Internal", "Standard", "Assets/Models/Weapons/M16/parts_obj/Hammer.obj"),
        ("Rifle Trigger",      "Rifle",    "Internal", "Standard", "Assets/Models/Weapons/M16/parts_obj/Trigger.obj"),
        ("Rifle Firing Pin",   "Rifle",    "Internal", "Standard", "Assets/Models/Weapons/M16/parts_obj/FiringPin.obj"),
        ("Gas Tube",           "Rifle",    "Internal", "Standard", "Assets/Models/Weapons/M16/parts_obj/GasTube.obj"),
        ("Recoil Buffer",      "Rifle",    "Internal", "Standard", "Assets/Models/Weapons/M16/parts_obj/Buffer.obj"),
        ("Buffer Tube",        "Rifle",    "Internal", "Standard", "Assets/Models/Weapons/M16/parts_obj/BufferTube.obj"),
        ("Bolt Catch",         "Rifle",    "Internal", "Standard", "Assets/Models/Weapons/M16/parts_obj/BoltCatch.obj"),
        ("Fire Selector",      "Rifle",    "Internal", "Standard", "Assets/Models/Weapons/M16/parts_obj/Selector.obj"),
        ("Mag Catch",          "Rifle",    "Internal", "Standard", "Assets/Models/Weapons/M16/parts_obj/MagCatch.obj"),
        ("Pistol Slide",       "Pistol",   "Internal", "Standard", "Assets/Models/Weapons/M1911/parts_obj/Slide.obj"),
        ("Pistol Hammer",      "Pistol",   "Internal", "Standard", "Assets/Models/Weapons/M1911/parts_obj/Hammer.obj"),
        ("Pistol Trigger",     "Pistol",   "Internal", "Standard", "Assets/Models/Weapons/M1911/parts_obj/Trigger.obj"),
        ("Disconnector",       "Pistol",   "Internal", "Standard", "Assets/Models/Weapons/M1911/parts_obj/Disconnector.obj"),
        ("Barrel Link",        "Pistol",   "Internal", "Standard", "Assets/Models/Weapons/M1911/parts_obj/BarrelLink.obj"),
        ("Extractor Claw",     "Pistol",   "Internal", "Standard", "Assets/Models/Weapons/M1911/parts_obj/Extractor.obj"),
        ("Ejector Block",      "Pistol",   "Internal", "Standard", "Assets/Models/Weapons/M1911/parts_obj/Ejector.obj"),
        ("Hammer Strut",       "Pistol",   "Internal", "Standard", "Assets/Models/Weapons/M1911/parts_obj/HammerStrut.obj"),
        ("Grip Safety",        "Pistol",   "Internal", "Standard", "Assets/Models/Weapons/M1911/parts_obj/GripSafety.obj")
    ];

    private static readonly (string Id, string Archetype)[] ArmsPresets =
    [
        ("M1911",                "Pistol"),
        ("M16",                  "Rifle"),
        ("ColtPython",           "Revolver"),
        ("BlueHeavyRifle",       "Heavy"),
        ("RedBeltMG",            "Heavy"),
        ("PurpleLaserCarbine",   "Rifle"),
        ("PurplePlasmaLauncher", "Heavy"),
        ("BlankWeapon",          "All")
    ];
    private static readonly string[] ModularReceivers = ["Assets/Models/Weapons/M16/parts_obj/UpperReceiver.obj", "Assets/Models/Weapons/M1911/parts_obj/Frame.obj"];
    private static readonly string[] ModularBarrels   = ["Assets/Models/Weapons/M16/parts_obj/Barrel.obj",        "Assets/Models/Weapons/M1911/parts_obj/Barrel.obj"];
    private static readonly string[] ModularMags      = ["Assets/Models/Weapons/M16/parts_obj/RearSight.obj"];
    private static readonly string[] ModularStocks    = ["Assets/Models/Weapons/M16/parts_obj/Buttstock.obj"];
    private static readonly string[] ModularGrips     = ["Assets/Models/Weapons/M16/parts_obj/PistolGrip.obj",    "Assets/Models/Weapons/M1911/parts_obj/Grips.obj"];
    private static readonly float[] SlowMoRates = [1.0f, 0.25f, 0.05f, 0.01f, 0.002f, 0.0f];

    private static readonly Vector4 HullColor = new(0.35f, 0.85f, 1.0f, 0.85f);
    private static readonly Vector4 SelectedColor = new(1.0f, 0.82f, 0.22f, 1.0f);
    private static readonly Vector4 SpineWireColor = new(0.45f, 1.0f, 0.55f, 0.75f);
    private static readonly Vector4 TrackBgColor = new(0.25f, 0.32f, 0.40f, 0.9f);
    private static readonly Vector4 TrackFillColor = new(0.30f, 0.95f, 0.55f, 1.0f);
    private static readonly Vector4 LinkMarkColor = new(1.0f, 0.55f, 0.20f, 1.0f);
    private static readonly Vector4 LinkDragColor = new(1.0f, 1.0f, 0.35f, 1.0f);

    private EditorViewport _view = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null;
    private Entity _secondaryLabel, _rackBtn, _symmetryBtn, _slowMoBtn, _spineBtn, _toolBtn, _spineStatsLabel, _springStatsLabel, _relStatsLabel, _eventLogLabel, _statusLabel, _summaryLabel, _wbBucketTitle, _entityBrowserTitle, _relationsTitle, _relCalloutLabel;
    private Entity _weaponNameInput, _springDiaInput, _springLenInput, _partScaleInput, _hoverTooltip, _tooltipTitle, _tooltipSub;
    private readonly Entity[] _wbSlots = new Entity[12];
    private readonly Entity[] _entitySlots = new Entity[10];
    private readonly Entity[] _relSlots = new Entity[10];
    private readonly Entity[] _trackLabels = new Entity[8];
    private readonly List<int> _wbBucketIndices = new(64);
    private readonly List<int> _entityBrowserIndices = new(16);
    private readonly List<string> _importedGlbPaths = new();
    private int _wbPageIndex;
    private int _importGlbCursor;
    private string _archetypeFilter = "All";
    private string _wbTypeFilter = "Receiver";
    private string _wbFactionFilter = "All";
    private string _customWeaponName = "CustomWeapon";
    private readonly Queue<string> _pending = new();
    private int _selectedSpring = -1;
    private int _selectedLink = -1;
    private int _draggedSimPart = -1;
    private float _rmbLinkStartY;
    private float _rmbLinkStartRatio;

    private int _armsPresetIdx;
    private int _slowMoIdx;
    private ShellSpineStyle _spineStyle = ShellSpineStyle.None;
    private float _spinePadding = 0.012f;
    private float _spineBlend = 0.022f;
    private readonly List<SpineNode> _spineNodes = new();
    private int _selectedSpineNode = -1;
    private bool _gizmoMode = true; // true = 3D Move/Scale/Rotate Gizmo always active on selected part (2), false = KSP Pick-Up (1)
    private bool _xrayMode = true;

    // Live 3D Arms state + Multi-Plane 2D Internal Rigid-Body/Particle Solver
    private WeaponDefinitionPrototype? _activeWeaponDef;
    private readonly WeaponActionSimulator _sim = new();
    private readonly InternalSimSolver _phys = new();
    private int _activePlaneIdx;
    private int _selectedBodyIdx = -1;
    private int _selectedPhysSpring = -1;
    private float _triggerPulseTimer;
    private Entity _weaponEntity = Entity.Null;
    private Entity _spineEntity = Entity.Null;
    private Entity _benchTableEntity = Entity.Null;
    private readonly List<Entity> _modularEntities = new();
    private int _modRecIdx, _modBarIdx, _modMagIdx, _modStkIdx, _modGrpIdx;
    private bool _isModularMode;
    private bool _prevXrayState;
    private bool _spineDirty;
    private int _draggedLinkIndex = -1;
    private int _draggedLinkPartIndex = -1;

    // KSP-style drag/place state for weapon parts & glue metaballs
    private readonly List<PlacedWeaponPart> _customParts = new();
    private int _selectedCustomPart = -1;
    private bool _draggingGlue;
    private int _draggingPartIdx = -1;
    private Entity _dragGhostEntity = Entity.Null;
    private Vector3 _dragGhostPos = new(0f, 0.05f, 0.05f);
    private Quaternion _dragGhostRot = Quaternion.Identity;
    private Vector3 _dragGhostScale = Vector3.One;

    private string _statusText = "Arms Workshop ready.";
    private bool _uiDirty = true;

    public TransformGizmo Gizmo { get; } = new() { ShowScale = true, Local = true, MoveSnap = 0.005f, RotateSnapDegrees = 5f };

    private readonly UnsavedGuard _leaveGuard = new();

    private EditorUndo? _edits;
    /// <summary>What Ctrl+Z takes back.</summary>
    public EditorUndo Edits => _edits ??= new EditorUndo(() => [_customParts.Select(p => p.WithoutLive()).ToList(), _spineNodes, _spineStyle, _spinePadding, _spineBlend, _activeWeaponDef?.ProceduralSprings, _phys.Blueprint], PutBack, SetStatus);

    private void PutBack(object?[] was)
    {
        foreach (var p in _customParts)
            if (p.Live.IsAlive()) DespawnEntity(p.Live);
        _customParts.Clear();
        foreach (var p in (List<PlacedWeaponPart>)was[0]!)
        {
            p.Live = SpawnEntity();
            AddComponent(p.Live, new TransformComponent { Position = _view.Origin + p.Position.ToDouble(), Rotation = p.Rotation, Scale = p.Scale });
            AddComponent(p.Live, new LoadMeshComponent { MeshPath = p.MeshPath });
            _customParts.Add(p);
        }
        _spineNodes.Clear();
        _spineNodes.AddRange((List<SpineNode>)was[1]!);
        (_spineStyle, _spinePadding, _spineBlend) = ((ShellSpineStyle)was[2]!, (float)was[3]!, (float)was[4]!);
        if (_activeWeaponDef != null && was[5] is List<WeaponProceduralSpring> springs) _activeWeaponDef.ProceduralSprings = springs;
        if (was[6] is InternalSimBlueprint mechanism && !StateCopy.Same(mechanism, _phys.Blueprint))
        {
            _phys.Load(mechanism);
            _activePlaneIdx = Math.Clamp(_activePlaneIdx, 0, Math.Max(mechanism.Planes.Count - 1, 0));
            _selectedPhysSpring = mechanism.Planes.Count == 0 ? -1 : Math.Min(_selectedPhysSpring, mechanism.Planes[_activePlaneIdx].Springs.Count - 1);
        }
        _selectedCustomPart = Math.Min(_selectedCustomPart, _customParts.Count - 1);
        _selectedSpineNode = Math.Min(_selectedSpineNode, _spineNodes.Count - 1);
        _selectedSpring = Math.Min(_selectedSpring, (_activeWeaponDef?.ProceduralSprings.Count ?? 0) - 1);
        ApplyXrayToCustomParts();
        _spineDirty = _uiDirty = true;
    }

    [Event]
    public void OnLeaving(ref UiScreenLeavingEvent ev)
    {
        if (ev.Cancelled || ev.From != ScreenId || !_leaveGuard.Holds(Edits.Changed)) return;
        ev.Cancelled = true;
        SetStatus(UnsavedGuard.Message);
    }

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, new Vector3D<double>(0, 5600, 0), "EditorOverlayDot") { MaxDistance = 12f };
    }

    [Event]
    public void OnWorkbenchAltClick(Entity<WorkbenchStationComponent> station, ref AltClickEvent ev)
    {
        if (ev.Handled) return;
        ev.Handled = true;
        bool isArmor = string.Equals(station.Comp.DefaultTab, "Armor", StringComparison.OrdinalIgnoreCase);
        if (!ev.Click)
        {
            ev.Result = $"Alt-click: Open {station.Comp.Label ?? (isArmor ? "Armor Workshop" : "Arms Workshop")}";
            return;
        }
        _screens.Show(isArmor ? ArmorWorkshopSystem.ScreenId : ScreenId);
        ev.Result = isArmor ? "Opened Armor Workshop." : "Opened Arms Workshop.";
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (_screens.CurrentScreen != ScreenId) return;
        if (!ev.Widget.IsAlive() || !ev.Widget.Has<WidgetClickActionComponent>()) return;
        string? action = ev.Widget.Get<WidgetClickActionComponent>().Action;
        if (string.IsNullOrEmpty(action) || !action.StartsWith("wb:", StringComparison.Ordinal)) return;
        _pending.Enqueue(action);
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (_screens.CurrentScreen != ScreenId) return;
        string val = (ev.Text ?? string.Empty).Trim();
        switch (ev.Action)
        {
            case "wb:set-name":
                if (val.Length > 0)
                {
                    _customWeaponName = SanitizeId(val);
                    if (_activeWeaponDef != null) _activeWeaponDef.ID = _customWeaponName;
                    SetText(_weaponNameInput, _customWeaponName);
                    SetStatus($"Weapon name set to '{_customWeaponName}'. Click Save Proto or Save Map to save under this name.");
                }
                break;
            case "wb:set-spring-dia":
                if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float diaMm) &&
                    _phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count && _phys.Blueprint.Planes[_activePlaneIdx].Springs.Count > 0)
                {
                    var springs = _phys.Blueprint.Planes[_activePlaneIdx].Springs;
                    _selectedPhysSpring = Math.Clamp(_selectedPhysSpring, 0, springs.Count - 1);
                    springs[_selectedPhysSpring].Diameter = Math.Clamp(diaMm * 0.001f, 0.003f, 0.060f);
                    _phys.WakeAll();
                    SetStatus($"Spring '{springs[_selectedPhysSpring].Name}' diameter -> {springs[_selectedPhysSpring].Diameter * 1000f:0.0} mm");
                }
                break;
            case "wb:set-spring-len":
                if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float lenMm) &&
                    _phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count && _phys.Blueprint.Planes[_activePlaneIdx].Springs.Count > 0)
                {
                    var springs = _phys.Blueprint.Planes[_activePlaneIdx].Springs;
                    _selectedPhysSpring = Math.Clamp(_selectedPhysSpring, 0, springs.Count - 1);
                    springs[_selectedPhysSpring].FreeLength = Math.Clamp(lenMm * 0.001f, 0.010f, 0.350f);
                    _phys.WakeAll();
                    SetStatus($"Spring '{springs[_selectedPhysSpring].Name}' length -> {springs[_selectedPhysSpring].FreeLength * 1000f:0} mm");
                }
                break;
            case "wb:set-part-scale":
                if (TryParseScale(val, out Vector3 newScale))
                {
                    if (_selectedCustomPart >= 0 && _selectedCustomPart < _customParts.Count)
                    {
                        var cp = _customParts[_selectedCustomPart];
                        cp.Scale = Vector3.Clamp(newScale, new Vector3(0.15f), new Vector3(5.0f));
                        if (cp.Live.IsAlive() && cp.Live.Has<TransformComponent>())
                        {
                            ref var t = ref cp.Live.Get<TransformComponent>();
                            t.Scale = cp.Scale;
                            t.WorldMatrix = t.LocalMatrix;
                        }
                        SetStatus($"Scaled {cp.Label} -> {cp.Scale.X:0.##}, {cp.Scale.Y:0.##}, {cp.Scale.Z:0.##}");
                    }
                    else
                    {
                        _dragGhostScale = Vector3.Clamp(newScale, new Vector3(0.15f), new Vector3(5.0f));
                        SetStatus($"Next part scale -> {_dragGhostScale.X:0.##}, {_dragGhostScale.Y:0.##}, {_dragGhostScale.Z:0.##}");
                    }
                }
                break;
        }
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

        while (_pending.Count > 0) HandleAction(_pending.Dequeue());

        _view.UpdateCamera(blockMouse: Gizmo.Dragging || _draggedLinkIndex >= 0 || _draggedSimPart >= 0 || _phys.GrabBody >= 0);
        HandleInput();

        StepArmsSimulation(deltaTime * SlowMoRates[_slowMoIdx]);
        Edits.Update(busy: Gizmo.Dragging || _draggingGlue || _draggingPartIdx >= 0);
        if (_draggingGlue || _draggingPartIdx >= 0) UpdateDragGhost();
        if (_spineDirty) SyncSpineShroudMesh();
        // Stage live procedural GPU springs directly from the 2D physics solver AND any custom prototype springs!
        _xray.WorkshopSolver = _phys.Blueprint != null ? (_view.Origin, Quaternion.Identity, _phys) : null;
        if (_activeWeaponDef is { ProceduralSprings.Count: > 0 })
            _xray.WorkshopSprings = (_view.Origin, Quaternion.Identity, _activeWeaponDef.ProceduralSprings, _activeWeaponDef.Mechanism, _sim.Firearm.Mechanism);
        else
            _xray.WorkshopSprings = null;

        DrawOverlay();
        UpdateHoverTooltip();
        if (_uiDirty) RefreshUi();
    }

    private void Attach(Entity root)
    {
        _root = _view.Screen = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _secondaryLabel = Proto.FindWidget(root, "SecondaryButton");
        _rackBtn = Proto.FindWidget(root, "RackButton");
        _symmetryBtn = Proto.FindWidget(root, "SymmetryButton");
        _slowMoBtn = Proto.FindWidget(root, "SlowMoButton");
        _spineBtn = Proto.FindWidget(root, "SpineButton");
        _toolBtn = Proto.FindWidget(root, "ToolButton");
        _spineStatsLabel = Proto.FindWidget(root, "SpineStatsLabel");
        _springStatsLabel = Proto.FindWidget(root, "SpringStatsLabel");
        _relStatsLabel = Proto.FindWidget(root, "RelStatsLabel");
        _eventLogLabel = Proto.FindWidget(root, "EventLogLabel");
        _statusLabel = Proto.FindWidget(root, "StatusLabel");
        _summaryLabel = Proto.FindWidget(root, "SummaryLabel");
        _wbBucketTitle = Proto.FindWidget(root, "WbBucketTitle");
        _entityBrowserTitle = Proto.FindWidget(root, "EntityBrowserTitle");
        _relationsTitle = Proto.FindWidget(root, "RelationsTitle");
        _relCalloutLabel = Proto.FindWidget(root, "RelCalloutLabel");
        _weaponNameInput = Proto.FindWidget(root, "WeaponNameInput");
        _springDiaInput = Proto.FindWidget(root, "SpringDiaInput");
        _springLenInput = Proto.FindWidget(root, "SpringLenInput");
        _partScaleInput = Proto.FindWidget(root, "PartScaleInput");
        _hoverTooltip = Proto.FindWidget(root, "HoverTooltip");
        _tooltipTitle = Proto.FindWidget(root, "TooltipTitle");
        _tooltipSub = Proto.FindWidget(root, "TooltipSub");
        for (int i = 0; i < _wbSlots.Length; i++)
            _wbSlots[i] = Proto.FindWidget(root, $"WbSlot{i}");
        for (int i = 0; i < _entitySlots.Length; i++)
            _entitySlots[i] = Proto.FindWidget(root, $"EntSlot{i}");
        for (int i = 0; i < _relSlots.Length; i++)
            _relSlots[i] = Proto.FindWidget(root, $"RelSlot{i}");
        for (int i = 0; i < _trackLabels.Length; i++)
            _trackLabels[i] = Proto.FindWidget(root, $"TrackLabel{i}");
        RebuildWbBucketSlots();

        _singlePlayer.Leave();
        _prevXrayState = _xray.Enabled;
        _view.EnsureCamera();
        SpawnWorkbenchTable();
        SetupStageForTab();
        _uiDirty = true;
    }

    private void SpawnWorkbenchTable()
    {
        if (_benchTableEntity.IsAlive()) DespawnEntity(_benchTableEntity);
        uint mesh = _brushes.CubeMesh(new Vector4(0.18f, 0.20f, 0.24f, 1.0f));
        if (mesh == 0) return;
        _benchTableEntity = SpawnEntity();
        AddComponent(_benchTableEntity, new TransformComponent
        {
            Position = _view.Origin + new Vector3D<double>(0.0, -0.16, 0.05),
            Rotation = Quaternion.Identity,
            Scale = new Vector3(1.8f, 0.08f, 1.2f)
        });
        AddComponent(_benchTableEntity, new RenderMeshComponent { MeshId = mesh });
    }

    private void Detach()
    {
        DespawnArmsEntities();
        if (_benchTableEntity.IsAlive()) DespawnEntity(_benchTableEntity);
        _benchTableEntity = Entity.Null;
        _xray.Enabled = _prevXrayState;
        _xray.WorkshopSolver = null;
        _xray.WorkshopSprings = null;
        _rigs.Preview = null;

        // Sweep any stray entities left on the isolated workbench stage
        var stray = new List<Entity>();
        var stageQ = new QueryDescription().WithAll<TransformComponent>().WithNone<WidgetRectComponent>();
        Core.World.Query(in stageQ, (Entity e, ref TransformComponent t) =>
        {
            if (e == _view.Camera || e == _view.Sun) return;
            if ((t.Position - _view.Origin).LengthSquared < 15.0 * 15.0) stray.Add(e);
        });
        for (int i = 0; i < stray.Count; i++)
            if (stray[i].IsAlive()) DespawnEntity(stray[i]);

        _view.Close();
        _root = _overlay = _secondaryLabel = _rackBtn = _symmetryBtn = _slowMoBtn = _spineBtn = _toolBtn = _spineStatsLabel = _springStatsLabel = _relStatsLabel = _eventLogLabel = _statusLabel = _summaryLabel = _wbBucketTitle = _entityBrowserTitle = _relationsTitle = _relCalloutLabel = _weaponNameInput = _springDiaInput = _springLenInput = _partScaleInput = _hoverTooltip = _tooltipTitle = _tooltipSub = Entity.Null;
        Array.Clear(_wbSlots);
        Array.Clear(_entitySlots);
        Array.Clear(_relSlots);
        Array.Clear(_trackLabels);
    }

    private void DespawnArmsEntities()
    {
        CancelPaletteDrag();
        if (_rigs.Preview?.Item == _weaponEntity) _rigs.Preview = null;
        DespawnHierarchy(_weaponEntity);
        _weaponEntity = Entity.Null;
        if (_spineEntity.IsAlive()) DespawnEntity(_spineEntity);
        _spineEntity = Entity.Null;
        foreach (var e in _modularEntities)
            DespawnHierarchy(e);
        _modularEntities.Clear();
        foreach (var p in _customParts)
            DespawnHierarchy(p.Live);
        _customParts.Clear();
        _spineNodes.Clear();
        _selectedSpineNode = -1;
        _selectedCustomPart = -1;
        _isModularMode = false;
        _spineDirty = false;
    }

    private void DespawnHierarchy(Entity root)
    {
        if (!root.IsAlive()) return;
        var toDespawn = new List<Entity> { root };
        var parents = new HashSet<Entity> { root };
        var q = new QueryDescription().WithAll<ParentComponent>();
        bool added = true;
        while (added)
        {
            added = false;
            Core.World.Query(in q, (Entity e, ref ParentComponent pc) =>
            {
                if (parents.Contains(pc.Parent) && parents.Add(e))
                {
                    toDespawn.Add(e);
                    added = true;
                }
            });
        }
        for (int i = toDespawn.Count - 1; i >= 0; i--)
            if (toDespawn[i].IsAlive()) DespawnEntity(toDespawn[i]);
    }

    private void SetupStageForTab()
    {
        _draggedLinkIndex = -1;
        _draggedLinkPartIndex = -1;
        _view.DespawnPreview();
        _xray.Enabled = _xrayMode;
        if (_benchTableEntity.IsAlive()) _benchTableEntity.Get<TransformComponent>().Position = _view.Origin + new Vector3D<double>(0.0, -0.16, 0.05);
        _view.Distance = 0.65f;
        _view.Pitch = 0.16f;
        _view.Yaw = 1.15f;
        _view.FocusOffset = new Vector3(0f, 0.06f, 0.04f);
        LoadArmsPreset(ArmsPresets[_armsPresetIdx].Id);
        _uiDirty = true;
    }

    private void LoadArmsPreset(string id)
    {
        Edits.Reset();
        DespawnArmsEntities();
        var protoDef = Proto.TryIndex<WeaponDefinitionPrototype>(id);
        if (protoDef != null)
        {
            _activeWeaponDef = WeaponActions.Clone(protoDef);
            _spineStyle = _activeWeaponDef.ShellSpine?.Style ?? ShellSpineStyle.None;
            _spinePadding = _activeWeaponDef.ShellSpine?.Padding ?? 0.012f;
            _spineBlend = _activeWeaponDef.ShellSpine?.BlendRadius ?? 0.022f;
            _spineNodes.Clear();
            if (_activeWeaponDef.ShellSpine?.ControlPoints is { Count: > 0 } pts)
            {
                var scales = _activeWeaponDef.ShellSpine.ControlScales;
                for (int i = 0; i < pts.Count; i++)
                    _spineNodes.Add(new SpineNode { Position = pts[i], Scale = i < scales.Count ? scales[i] : Vector3.One });
            }
            _selectedSpineNode = _spineNodes.Count - 1;
            if (_activeWeaponDef.ModularParts is { Count: > 0 } mparts)
            {
                foreach (var mp in mparts)
                {
                    Entity live = SpawnEntity();
                    AddComponent(live, new TransformComponent
                    {
                        Position = _view.Origin + mp.Position.ToDouble(),
                        Rotation = mp.Rotation,
                        Scale = mp.Scale
                    });
                    AddComponent(live, new LoadMeshComponent { MeshPath = mp.MeshPath });
                    _customParts.Add(new PlacedWeaponPart
                    {
                        Label = mp.Label,
                        MeshPath = mp.MeshPath,
                        Position = mp.Position,
                        Rotation = mp.Rotation,
                        Scale = mp.Scale,
                        Live = live
                    });
                }
            }
        }
        else
        {
            _activeWeaponDef = new WeaponDefinitionPrototype { ID = id };
            if (id == "BlankWeapon")
            {
                _spineStyle = ShellSpineStyle.None;
                _activeWeaponDef.Function.Kind = WeaponKind.Firearm;
            }
            else if (id == "CompoundCrossbow")
            {
                _activeWeaponDef.Function.Kind = WeaponKind.Bow;
                _spineStyle = ShellSpineStyle.None;
            }
            else if (id == "WarhammerMelee")
            {
                _activeWeaponDef.Function.Kind = WeaponKind.Blunt;
                _spineStyle = ShellSpineStyle.None;
            }
            else if (Proto.TryIndex<WeaponDefinitionPrototype>("M1911") is { } m1911)
            {
                _activeWeaponDef = WeaponActions.Clone(m1911);
            }
        }

        // Load firearms chambered & cocked on the Workbench so Pull Trigger immediately fires & cycles internals!
        bool origChambered = _activeWeaponDef.Function.StartChambered;
        if (_activeWeaponDef.Function.Kind == WeaponKind.Firearm && !(_activeWeaponDef.Mechanism?.HasCylinder ?? false))
            _activeWeaponDef.Function.StartChambered = true;
        _sim.Reset(_activeWeaponDef);
        _activeWeaponDef.Function.StartChambered = origChambered;

        // Spawn the real 3D skeletal or static weapon mesh on the Workbench stage!
        string meshPath = !string.IsNullOrEmpty(_activeWeaponDef.Skeleton) ? _activeWeaponDef.Skeleton : _activeWeaponDef.Model;
        if (!string.IsNullOrEmpty(meshPath))
        {
            _weaponEntity = SpawnEntity();
            AddComponent(_weaponEntity, new TransformComponent
            {
                Position = _view.Origin,
                Rotation = Quaternion.Identity,
                Scale = Vector3.One
            });
            AddComponent(_weaponEntity, new LoadMeshComponent { MeshPath = meshPath });
            if (_activeWeaponDef.Materials.Count > 0)
                AddComponent(_weaponEntity, new MaterialComponent { Slots = _activeWeaponDef.Materials.ToList() });
            AddComponent(_weaponEntity, new WeaponModelComponent
            {
                Weapon = _activeWeaponDef.ID,
                Owner = Entity.Null,
                Item = _weaponEntity
            });
            _rigs.Preview = (_weaponEntity, _sim);
        }

        _selectedSpring = _activeWeaponDef.ProceduralSprings.Count > 0 ? 0 : -1;
        _selectedLink = (_activeWeaponDef.Mechanism?.Links.Count ?? 0) > 0 ? 0 : -1;
        _customWeaponName = id == "BlankWeapon" ? "CustomWeapon" : _activeWeaponDef.ID;
        SetText(_weaponNameInput, _customWeaponName);
        ApplyXrayToCustomParts();

        // Load real Multi-Plane 2D Internal Physics Solver for this firearm!
        _phys.Load(InternalSimPresets.BuildFor(id));
        _activePlaneIdx = 0;
        _selectedBodyIdx = -1;
        _selectedPhysSpring = (_phys.Blueprint?.Planes.Count > 0 && _phys.Blueprint.Planes[0].Springs.Count > 0) ? 0 : -1;
        _triggerPulseTimer = 0f;

        SyncSpineShroudMesh();
        RebuildEntityBrowser();
        SetStatus(id == "BlankWeapon"
            ? "Blank weapon bay: pick an Archetype & click parts on the left, or + Body / + Blocker / + Gas Port."
            : $"Loaded '{id}' 2D Solver — LMB drag ANY internal part (Slide, Hammer, SlideStop, Safety, Trigger) live!");
    }

    private void RebuildModularAssembly()
    {
        foreach (var e in _modularEntities)
            if (e.IsAlive()) DespawnEntity(e);
        _modularEntities.Clear();

        ReadOnlySpan<string> paths =
        [
            ModularReceivers[_modRecIdx],
            ModularBarrels[_modBarIdx],
            ModularMags[_modMagIdx],
            ModularStocks[_modStkIdx],
            ModularGrips[_modGrpIdx]
        ];
        for (int i = 0; i < paths.Length; i++)
        {
            Entity part = SpawnEntity();
            AddComponent(part, new TransformComponent { Position = _view.Origin, Rotation = Quaternion.Identity, Scale = Vector3.One });
            AddComponent(part, new LoadMeshComponent { MeshPath = paths[i] });
            _modularEntities.Add(part);
        }
        _uiDirty = true;
    }

    private (Vector3 Center, Vector3 Size) ComputeCurrentSpineEnvelope()
    {
        Vector3 min = new(-0.022f, 0.0f, -0.04f);
        Vector3 max = new(0.022f, 0.075f, 0.16f);
        for (int i = 0; i < _spineNodes.Count; i++)
        {
            Vector3 p = _spineNodes[i].Position;
            Vector3 r = new Vector3(_spineBlend) * _spineNodes[i].Scale;
            min = Vector3.Min(min, p - r);
            max = Vector3.Max(max, p + r);
        }
        Span<(Vector3 Min, Vector3 Max)> bounds = [(min, max)];
        var (bMin, bMax) = WeaponSeamWelder.ComputeShroudBounds(bounds, _spinePadding);
        return ((bMin + bMax) * 0.5f, bMax - bMin);
    }

    private void SyncSpineShroudMesh()
    {
        _spineDirty = false;
        // Start with ZERO metaballs until the user explicitly drags/adds glue nodes!
        if (_spineStyle == ShellSpineStyle.None || _spineNodes.Count == 0)
        {
            if (_spineEntity.IsAlive()) DespawnEntity(_spineEntity);
            _spineEntity = Entity.Null;
            return;
        }

        Vector4 color = _spineStyle switch
        {
            ShellSpineStyle.Stamped  => new Vector4(0.32f, 0.38f, 0.30f, 1.0f),
            ShellSpineStyle.Machined => new Vector4(0.18f, 0.21f, 0.26f, 1.0f),
            ShellSpineStyle.Grown    => new Vector4(0.42f, 0.22f, 0.56f, 1.0f),
            _ => new Vector4(0.4f, 0.4f, 0.4f, 1.0f)
        };

        var balls = new List<MetaballMeshBuilder.Ball>(_spineNodes.Count);
        float baseR = 0.022f + _spinePadding;
        for (int i = 0; i < _spineNodes.Count; i++)
            balls.Add(new MetaballMeshBuilder.Ball(_spineNodes[i].Position, _spineNodes[i].Scale * baseR));

        bool flat = _spineStyle == ShellSpineStyle.Machined;
        var (verts, idx) = MetaballMeshBuilder.Build(
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(balls),
            _spineBlend,
            color,
            flatShaded: flat,
            resolution: 18);

        if (verts.Length == 0) return;
        uint meshId = _meshes.UploadDynamicMesh(verts, idx);
        if (meshId == 0) return;

        if (_spineEntity.IsAlive()) DespawnEntity(_spineEntity);
        _spineEntity = SpawnEntity();
        AddComponent(_spineEntity, new TransformComponent
        {
            Position = _view.Origin,
            Rotation = Quaternion.Identity,
            Scale = Vector3.One
        });
        AddComponent(_spineEntity, new RenderMeshComponent { MeshId = meshId });
    }

    // -------------------------------------------------------------------------
    // KSP-Style Click-and-Place Palette for Weapon Parts & Glue Metaballs
    // -------------------------------------------------------------------------

    private void BeginGlueDrag(Vector3? initialScale = null)
    {
        CancelPaletteDrag();
        if (_spineStyle == ShellSpineStyle.None) _spineStyle = ShellSpineStyle.Stamped;
        _draggingGlue = true;
        _dragGhostRot = Quaternion.Identity;
        _dragGhostScale = initialScale ?? Vector3.One;

        // Build a single preview metaball sphere mesh for the cursor ghost
        Span<MetaballMeshBuilder.Ball> single = [new(Vector3.Zero, 0.022f + _spinePadding)];
        var (verts, idx) = MetaballMeshBuilder.Build(single, _spineBlend, new Vector4(0.35f, 1.0f, 0.55f, 1f), flatShaded: false, resolution: 12);
        uint meshId = verts.Length > 0 ? _meshes.UploadDynamicMesh(verts, idx) : _brushes.CubeMesh(new Vector4(0.35f, 1f, 0.55f, 1f));
        if (meshId != 0)
        {
            _dragGhostEntity = SpawnEntity();
            AddComponent(_dragGhostEntity, new TransformComponent { Position = _view.Origin, Rotation = Quaternion.Identity, Scale = _dragGhostScale });
            AddComponent(_dragGhostEntity, new RenderMeshComponent { MeshId = meshId });
        }
        SetStatus("Placing Glue Metaball: LMB to stick, [ / ] to resize, click left palette or Del to delete, press 2 for XYZ Scale Gizmo.");
    }

    private void BeginPartDrag(int paletteIdx, Vector3? initialScale = null)
    {
        if (paletteIdx < 0 || paletteIdx >= WeaponPartPalette.Length) return;
        CancelPaletteDrag();
        _draggingPartIdx = paletteIdx;
        _dragGhostRot = Quaternion.Identity;
        _dragGhostScale = initialScale ?? Vector3.One;

        var spec = WeaponPartPalette[paletteIdx];
        _dragGhostEntity = SpawnEntity();
        AddComponent(_dragGhostEntity, new TransformComponent { Position = _view.Origin, Rotation = Quaternion.Identity, Scale = _dragGhostScale });
        AddComponent(_dragGhostEntity, new LoadMeshComponent { MeshPath = spec.MeshPath });
        ApplyMaterialToWeaponPartEntity(_dragGhostEntity, spec.PartType, spec.Label);
        SetStatus($"Placing {spec.Label}: move near Receiver socket to snap (Alt = free), Q/E/W/S/A/D rotate, LMB place & move with 3D Gizmo.");
    }

    private void CancelPaletteDrag()
    {
        _draggingGlue = false;
        _draggingPartIdx = -1;
        if (_dragGhostEntity.IsAlive()) DespawnEntity(_dragGhostEntity);
        _dragGhostEntity = Entity.Null;
    }

    private bool _dragSnappedToSocket;
    private Vector3 _dragSnappedMarker;

    private void UpdateDragGhost()
    {
        _dragSnappedToSocket = false;
        if (!_view.Camera.IsAlive() || !EditorViewport.TryMouseRay(out Vector3D<double> rayOriginW, out Vector3 rayDir)) return;

        // Intersect mouse ray with the weapon centerline plane (camera-facing plane through Focus, or X=0 side plane)
        _view.Basis(out Vector3 camFwd, out _, out _);
        Vector3 planeOrigin = (_view.Focus - _view.Origin).ToFloat();
        Vector3 planeNormal = MathF.Abs(camFwd.X) > 0.35f ? Vector3.UnitX : -camFwd;
        Vector3 rayOrigin = (rayOriginW - _view.Origin).ToFloat();

        float denom = Vector3.Dot(rayDir, planeNormal);
        if (MathF.Abs(denom) > 1e-4f)
        {
            float t = Vector3.Dot(planeOrigin - rayOrigin, planeNormal) / denom;
            if (t > 0.05f && t < 5f)
            {
                Vector3 hit = rayOrigin + rayDir * t;
                // Snap to 5mm grid for clean alignment
                const float snap = 0.005f;
                _dragGhostPos = new Vector3(
                    MathF.Round(hit.X / snap) * snap,
                    MathF.Round(hit.Y / snap) * snap,
                    MathF.Round(hit.Z / snap) * snap);

                // Canonical Receiver Socket Auto-Snap (hold Alt to bypass snap)
                if (_draggingPartIdx >= 0 && _draggingPartIdx < WeaponPartPalette.Length &&
                    !Input.IsKeyDown(Key.AltLeft) && !Input.IsKeyDown(Key.AltRight))
                {
                    string partType = WeaponPartPalette[_draggingPartIdx].PartType;
                    if (!string.Equals(partType, "Receiver", StringComparison.Ordinal))
                    {
                        for (int s = 0; s < CanonicalSockets.Length; s++)
                        {
                            if (!string.Equals(CanonicalSockets[s].SlotType, partType, StringComparison.Ordinal)) continue;
                            Vector3 localM = CanonicalSockets[s].LocalMarker;
                            // Check placed Receivers first, then origin if a Receiver/modular frame is at origin
                            float bestDist = 0.22f;
                            for (int r = 0; r < _customParts.Count; r++)
                            {
                                var rec = _customParts[r];
                                if (!string.Equals(rec.PartType, "Receiver", StringComparison.Ordinal)) continue;
                                Vector3 worldM = rec.Position + Vector3.Transform(localM, rec.Rotation);
                                float d = Vector3.Distance(hit, worldM);
                                if (d < bestDist)
                                {
                                    bestDist = d;
                                    _dragGhostPos = rec.Position;
                                    _dragGhostRot = rec.Rotation;
                                    _dragSnappedToSocket = true;
                                    _dragSnappedMarker = worldM;
                                }
                            }
                            if (!_dragSnappedToSocket && (_isModularMode || _weaponEntity.IsAlive()))
                            {
                                float d = Vector3.Distance(hit, localM);
                                if (d < bestDist)
                                {
                                    _dragGhostPos = Vector3.Zero;
                                    _dragGhostRot = Quaternion.Identity;
                                    _dragSnappedToSocket = true;
                                    _dragSnappedMarker = localM;
                                }
                            }
                        }
                    }
                }
            }
        }

        if (_dragGhostEntity.IsAlive() && _dragGhostEntity.Has<TransformComponent>())
        {
            ref var t = ref _dragGhostEntity.Get<TransformComponent>();
            t.Position = _view.Origin + _dragGhostPos.ToDouble();
            t.Rotation = _dragGhostRot;
            t.Scale = _dragGhostScale;
            t.WorldMatrix = t.LocalMatrix;
        }
    }

    private void CommitPaletteDrag(bool keepPlacing)
    {
        if (_draggingGlue)
        {
            _spineNodes.Add(new SpineNode { Position = _dragGhostPos, Scale = _dragGhostScale });
            _selectedSpineNode = _spineNodes.Count - 1;
            _selectedCustomPart = -1;
            _spineDirty = true;
            if (!keepPlacing) CancelPaletteDrag();
            SetStatus($"Stuck Glue Metaball #{_spineNodes.Count}. Press 2 for 3D Move/Scale Gizmo, or click to pick up.");
        }
        else if (_draggingPartIdx >= 0 && _draggingPartIdx < WeaponPartPalette.Length)
        {
            var spec = WeaponPartPalette[_draggingPartIdx];
            Entity live = SpawnEntity();
            AddComponent(live, new TransformComponent
            {
                Position = _view.Origin + _dragGhostPos.ToDouble(),
                Rotation = _dragGhostRot,
                Scale = _dragGhostScale
            });
            AddComponent(live, new LoadMeshComponent { MeshPath = spec.MeshPath });
            _customParts.Add(new PlacedWeaponPart
            {
                Label = spec.Label,
                PartType = spec.PartType,
                MeshPath = spec.MeshPath,
                Position = _dragGhostPos,
                Rotation = _dragGhostRot,
                Scale = _dragGhostScale,
                Live = live
            });
            _selectedCustomPart = _customParts.Count - 1;
            _selectedSpineNode = -1;
            _selectedSpring = -1;
            _gizmoMode = true;
            ApplyXrayToCustomParts();
            if (!keepPlacing) CancelPaletteDrag();
            SetStatus(_dragSnappedToSocket
                ? $"Snapped {spec.Label} to Receiver {spec.PartType} socket — drag 3D Gizmo arrows to fine-tune, G to re-grab, Del to remove."
                : $"Placed {spec.Label} — drag 3D Gizmo arrows to move/rotate/scale, G to pick up onto cursor, Del to remove.");
        }
    }

    private void StepArmsSimulation(float dt)
    {
        if (dt <= 0f) return;
        if (_triggerPulseTimer > 0f)
        {
            _phys.TriggerHeld = true;
            _triggerPulseTimer -= dt;
            if (_triggerPulseTimer <= 0f) _phys.TriggerHeld = false;
        }
        _phys.Step(dt, highPrecision: true);
        Sync3DBonesFromInternalSim();
        _uiDirty = true;
    }

    /// <summary>Drives the 3D skeletal firearm mesh bones directly from the live 2D internal physics solver bodies!</summary>
    private void Sync3DBonesFromInternalSim()
    {
        if (_phys.Blueprint == null || _activeWeaponDef?.Mechanism is not { } mech || _sim.Firearm.Mechanism is not { } mState) return;
        for (int p = 0; p < _phys.Blueprint.Planes.Count && p < _phys.PlaneStates.Length; p++)
        {
            var plane = _phys.Blueprint.Planes[p];
            var pst = _phys.PlaneStates[p];
            for (int i = 0; i < plane.Bodies.Count && i < pst.Bodies.Length; i++)
            {
                var def = plane.Bodies[i];
                var bs = pst.Bodies[i];
                // Match by body name or bone name to MechanismPart so WeaponRigSystem poses the 3D gun in lockstep!
                int mIdx = mech.IndexOf(def.Name);
                if (mIdx < 0 && !string.IsNullOrEmpty(def.Bone))
                {
                    for (int k = 0; k < mech.Parts.Count; k++)
                        if (string.Equals(mech.Parts[k].Bone, def.Bone, StringComparison.OrdinalIgnoreCase)) { mIdx = k; break; }
                }
                if (mIdx < 0 || mIdx >= mState.X.Length) continue;
                var mp = mech.Parts[mIdx];
                if (mp.Motion == MechanismMotion.Turn)
                {
                    float ang = MathF.Abs(bs.Angle);
                    mState.X[mIdx] = Math.Clamp(ang * MathF.Max(0.01f, mp.Arm), 0f, mp.Travel);
                }
                else
                {
                    float back = MathF.Max(0f, bs.HomePos.X - bs.Pos.X);
                    mState.X[mIdx] = Math.Clamp(back, 0f, mp.Travel);
                }
            }
        }
    }

    private void SaveCurrentWorkbenchItem()
    {
        string typedName = ReadLiveName();
        if (_activeWeaponDef != null)
        {
            _activeWeaponDef.ID = typedName;
            _activeWeaponDef.ShellSpine = (_spineStyle == ShellSpineStyle.None || _spineNodes.Count == 0)
                ? null
                : new WeaponShellSpineSpec
                {
                    Style = _spineStyle,
                    Padding = _spinePadding,
                    BlendRadius = _spineBlend,
                    ControlPoints = _spineNodes.Select(n => n.Position).ToList(),
                    ControlScales = _spineNodes.Select(n => n.Scale).ToList()
                };
            _activeWeaponDef.ModularParts = _customParts.Select(cp => new ModularWeaponPartSpec
            {
                Label = cp.Label,
                MeshPath = cp.MeshPath,
                Position = cp.Position,
                Rotation = cp.Rotation,
                Scale = cp.Scale
            }).ToList();
            string path = WeaponActions.Save(_activeWeaponDef);
            Edits.Saved();
            SetStatus($"Saved Weapon Prototype '{_activeWeaponDef.ID}' ({_customParts.Count} parts, {_spineNodes.Count} metaballs) -> {Path.GetFileName(path)}");
        }
    }

    private void SaveWorkbenchAsMapStamp()
    {
        string baseName = ReadLiveName();
        string name = $"{baseName}_Stamp";
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("# Workbench Map/Stamp Export");
        sb.AppendLine("- type: entity");
        sb.AppendLine("  id: MapSettings");
        sb.AppendLine("  components:");
        sb.AppendLine("  - type: MapInfo");
        sb.AppendLine($"    name: {name}");
        foreach (var cp in _customParts)
        {
            sb.AppendLine("- type: entity");
            sb.AppendLine("  components:");
            sb.AppendLine("  - type: Transform");
            sb.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "    position: [{0:0.####}, {1:0.####}, {2:0.####}]", cp.Position.X, cp.Position.Y, cp.Position.Z));
            sb.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "    scale: [{0:0.###}, {1:0.###}, {2:0.###}]", cp.Scale.X, cp.Scale.Y, cp.Scale.Z));
            sb.AppendLine("  - type: LoadMesh");
            sb.AppendLine($"    meshPath: \"{cp.MeshPath}\"");
        }
        string dir = Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Maps"))
            ? Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Maps", "Stamps")
            : Path.Combine(AppContext.BaseDirectory, "Assets", "Maps", "Stamps");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"{name}.yml");
        File.WriteAllText(path, sb.ToString());
        SetStatus($"Saved Map/Stamp '{name}.yml' ({_customParts.Count} parts) -> Assets/Maps/Stamps.");
    }

    private void HandleAction(string action)
    {
        if (action == "wb:palette-trash")
        {
            if (_draggingGlue || _draggingPartIdx >= 0) { CancelPaletteDrag(); SetStatus("Deleted held item into palette."); }
            return;
        }
        if (action == "wb:tool-toggle")
        {
            _gizmoMode = !_gizmoMode;
            if (_gizmoMode) CancelPaletteDrag();
            SetStatus(_gizmoMode ? "Tool: 3D Move/Scale/Rotate Gizmo (2)" : "Tool: KSP Pick-Up / Place (1)");
            return;
        }
        if (action == "wb:drag-glue")
        {
            if (_draggingGlue || _draggingPartIdx >= 0) { CancelPaletteDrag(); SetStatus("Deleted held item into palette."); return; }
            BeginGlueDrag();
            return;
        }
        if (action.StartsWith("wb:arch:", StringComparison.Ordinal))
        {
            _archetypeFilter = action["wb:arch:".Length..];
            _wbPageIndex = 0;
            RebuildWbBucketSlots();
            RebuildEntityBrowser();
            SetStatus($"Archetype filter: {_archetypeFilter} (parts & weapons scoped to compatible archetype)");
            return;
        }
        if (action == "wb:page-prev")
        {
            if (_wbPageIndex > 0) { _wbPageIndex--; RebuildWbBucketSlots(); }
            return;
        }
        if (action == "wb:page-next")
        {
            int maxPage = Math.Max(0, (_wbBucketIndices.Count - 1) / _wbSlots.Length);
            if (_wbPageIndex < maxPage) { _wbPageIndex++; RebuildWbBucketSlots(); }
            return;
        }
        if (action == "wb:part-scale-reset")
        {
            if (_selectedCustomPart >= 0 && _selectedCustomPart < _customParts.Count)
            {
                var cp = _customParts[_selectedCustomPart];
                cp.Scale = Vector3.One;
                if (cp.Live.IsAlive() && cp.Live.Has<TransformComponent>())
                {
                    ref var t = ref cp.Live.Get<TransformComponent>();
                    t.Scale = Vector3.One;
                    t.WorldMatrix = t.LocalMatrix;
                }
                SetText(_partScaleInput, "1.00");
                SetStatus($"Reset scale of {cp.Label} to 1.00.");
            }
            return;
        }
        if (action == "wb:import-glb")
        {
            ImportNextCustomGlb();
            return;
        }
        if (action.StartsWith("wb:type:", StringComparison.Ordinal))
        {
            if (_draggingGlue || _draggingPartIdx >= 0) { CancelPaletteDrag(); SetStatus("Deleted held item into palette."); return; }
            _wbTypeFilter = action["wb:type:".Length..];
            _wbPageIndex = 0;
            RebuildWbBucketSlots();
            SetStatus($"Parts: {_archetypeFilter} | {_wbTypeFilter} [{_wbFactionFilter}] ({_wbBucketIndices.Count})");
            return;
        }
        if (action.StartsWith("wb:faction:", StringComparison.Ordinal))
        {
            if (_draggingGlue || _draggingPartIdx >= 0) { CancelPaletteDrag(); SetStatus("Deleted held item into palette."); return; }
            _wbFactionFilter = action["wb:faction:".Length..];
            _wbPageIndex = 0;
            RebuildWbBucketSlots();
            SetStatus($"Parts: {_archetypeFilter} | {_wbTypeFilter} [{_wbFactionFilter}] ({_wbBucketIndices.Count})");
            return;
        }
        if (action.StartsWith("wb:slot:", StringComparison.Ordinal)
            && int.TryParse(action.AsSpan("wb:slot:".Length), out int slotIdx))
        {
            if (_draggingGlue || _draggingPartIdx >= 0) { CancelPaletteDrag(); SetStatus("Deleted held item into palette."); return; }
            int listIdx = _wbPageIndex * _wbSlots.Length + slotIdx;
            if (listIdx >= 0 && listIdx < _wbBucketIndices.Count)
            {
                int palIdx = _wbBucketIndices[listIdx];
                if (Input.IsKeyDownRaw(Key.ShiftLeft) || Input.IsKeyDownRaw(Key.ShiftRight))
                    EquipSingleSlotPart(palIdx);
                else
                    BeginPartDrag(palIdx);
            }
            return;
        }
        if (action.StartsWith("wb:drag-part:", StringComparison.Ordinal)
            && int.TryParse(action.AsSpan("wb:drag-part:".Length), out int partIdx))
        {
            if (_draggingGlue || _draggingPartIdx >= 0) { CancelPaletteDrag(); SetStatus("Deleted held item into palette."); return; }
            BeginPartDrag(partIdx);
            return;
        }

        if (action.StartsWith("wb:rel:", StringComparison.Ordinal)
            && int.TryParse(action.AsSpan("wb:rel:".Length), out int relIdx))
        {
            if (_phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count)
            {
                var plane = _phys.Blueprint.Planes[_activePlaneIdx];
                var pst = _phys.PlaneStates[_activePlaneIdx];
                if (relIdx >= 0 && relIdx < plane.Blockers.Count)
                {
                    var blk = plane.Blockers[relIdx];
                    int ib = pst.BlockerBodyIdx[relIdx];
                    if (ib >= 0 && ib < pst.Bodies.Length)
                    {
                        float cur = InternalSimSolver.ReadMetric(pst.Bodies[ib], blk.BlockerMetric);
                        bool engaged = cur >= blk.ActiveMin && cur <= blk.ActiveMax;
                        float target = engaged ? (blk.ActiveMin - 0.005f) : (blk.ActiveMin + 0.003f);
                        InternalSimSolver.WriteMetric(ref pst.Bodies[ib], blk.BlockerMetric, target);
                        _phys.WakeAll();
                        SetStatus($"{blk.Name}: {(engaged ? "RELEASED" : "ENGAGED")} ({blk.BlockerBody} -> blocks {blk.TargetBody})");
                    }
                }
            }
            return;
        }
        if (action.StartsWith("wb:entity:", StringComparison.Ordinal)
            && int.TryParse(action.AsSpan("wb:entity:".Length), out int entIdx))
        {
            if (entIdx >= 0 && entIdx < _entityBrowserIndices.Count)
            {
                int preset = _entityBrowserIndices[entIdx];
                _leaveGuard.Switch(Edits.Changed, ArmsPresets[preset].Id, SetStatus, id =>
                {
                    _armsPresetIdx = preset;
                    LoadArmsPreset(id);
                });
            }
            return;
        }

        switch (action)
        {
            case "wb:secondary":
                _triggerPulseTimer = 0.055f;
                _phys.TriggerHeld = true;
                _phys.WakeAll();
                SetStatus("Pulling physical Trigger -> breaks Sear -> Hammer hits FiringPin -> Primer -> Gas Port!");
                break;
            case "wb:rack":
                if (_phys.Blueprint != null && _activePlaneIdx < _phys.PlaneStates.Length)
                {
                    var pst = _phys.PlaneStates[_activePlaneIdx];
                    if (pst.BoltIdx >= 0 && pst.BoltIdx < pst.Bodies.Length)
                    {
                        pst.Bodies[pst.BoltIdx].Vel.X = -6.2f;
                        _phys.WakeAll();
                        SetStatus("Racked Slide/Bolt rearward -> physically cocks Hammer, ejects/feeds, hits Slide Lock if UP!");
                    }
                    else
                    {
                        // Revolver: manually cock Hammer back!
                        var plane = _phys.Blueprint.Planes[_activePlaneIdx];
                        for (int i = 0; i < plane.Bodies.Count; i++)
                            if (plane.Bodies[i].Name.Equals("Hammer", StringComparison.OrdinalIgnoreCase))
                            {
                                pst.Bodies[i].Angle = pst.Bodies[i].HomeAngle;
                                _phys.WakeAll();
                                SetStatus("Cocked Hammer back onto Sear notch.");
                                break;
                            }
                    }
                }
                break;
            case "wb:cock":
                if (_phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count)
                {
                    // Toggle Slide Lock / Bolt Catch UP or DOWN!
                    var plane = _phys.Blueprint.Planes[_activePlaneIdx];
                    var pst = _phys.PlaneStates[_activePlaneIdx];
                    bool toggled = false;
                    for (int k = 0; k < plane.Blockers.Count; k++)
                    {
                        var blk = plane.Blockers[k];
                        if (!blk.AutoEngageOnEmptyMag && !blk.Name.Contains("Lock", StringComparison.OrdinalIgnoreCase) && !blk.Name.Contains("Catch", StringComparison.OrdinalIgnoreCase))
                            continue;
                        int ib = pst.BlockerBodyIdx[k];
                        if (ib < 0) continue;
                        float cur = InternalSimSolver.ReadMetric(pst.Bodies[ib], blk.BlockerMetric);
                        bool up = cur >= blk.ActiveMin && cur <= blk.ActiveMax;
                        InternalSimSolver.WriteMetric(ref pst.Bodies[ib], blk.BlockerMetric, up ? 0f : (blk.ActiveMin + 0.003f));
                        _phys.WakeAll();
                        SetStatus($"{blk.Name}: {(up ? "DROPPED (Slide/Bolt freed!)" : "LIFTED (Slide/Bolt blocked from going forward!)")}");
                        toggled = true;
                        break;
                    }
                    if (!toggled)
                    {
                        // Fallback: cock hammer
                        for (int i = 0; i < plane.Bodies.Count; i++)
                            if (plane.Bodies[i].Name.Equals("Hammer", StringComparison.OrdinalIgnoreCase))
                            {
                                pst.Bodies[i].Angle = pst.Bodies[i].HomeAngle;
                                _phys.WakeAll();
                                SetStatus("Cocked Hammer onto Sear notch.");
                                break;
                            }
                    }
                }
                break;
            case "wb:safety":
                if (_phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count)
                {
                    var plane = _phys.Blueprint.Planes[_activePlaneIdx];
                    var pst = _phys.PlaneStates[_activePlaneIdx];
                    bool found = false;
                    for (int k = 0; k < plane.Blockers.Count; k++)
                    {
                        var blk = plane.Blockers[k];
                        if (!blk.Name.Contains("Safe", StringComparison.OrdinalIgnoreCase)) continue;
                        int ib = pst.BlockerBodyIdx[k];
                        if (ib < 0) continue;
                        float cur = InternalSimSolver.ReadMetric(pst.Bodies[ib], blk.BlockerMetric);
                        bool safe = cur >= blk.ActiveMin && cur <= blk.ActiveMax;
                        InternalSimSolver.WriteMetric(ref pst.Bodies[ib], blk.BlockerMetric, safe ? 0f : (blk.ActiveMin + 0.25f));
                        _phys.WakeAll();
                        SetStatus(safe ? "Safety: FIRE (Trigger freed)" : "Safety: SAFE (Trigger physically blocked!)");
                        found = true;
                        break;
                    }
                    if (!found) SetStatus("No Safety blocker on this plane (+ Blocker to add one).");
                }
                break;
            case "wb:mag":
                if (_phys.Blueprint != null)
                {
                    if (_phys.Blueprint.Planes.Count > 1)
                    {
                        _activePlaneIdx = (_activePlaneIdx + 1) % _phys.Blueprint.Planes.Count;
                        SetStatus($"Switched active 2D Plane -> #{_activePlaneIdx}: {_phys.Blueprint.Planes[_activePlaneIdx].Name}");
                    }
                    else
                    {
                        // Add a second 2D plane (TopXZ) to demonstrate multi-plane editing on any gun!
                        var topPlane = new SimPlaneBlueprint
                        {
                            Name = "TopXZ (Extractor/Cross)",
                            Kind = SimPlaneKind.TopXZ,
                            PlaneOffset = 0.062f
                        };
                        topPlane.Bodies.Add(new RigidPart2D
                        {
                            Name = "Extractor",
                            Mass = 0.015f,
                            StartPos = new Vector2(0.015f, 0.012f),
                            Color = new Vector4(0.45f, 0.95f, 0.90f, 1f),
                            Nodes = [new ContactNode2D { Label = "Claw", LocalPos = new Vector2(0.014f, -0.004f), Radius = 0.004f }],
                            Shapes = [new ConvexPoly2D { Vertices = [new(-0.016f,-0.003f), new(0.016f,-0.003f), new(0.016f,0.003f), new(-0.016f,0.003f)] }]
                        });
                        topPlane.Joints.Add(new Joint2D { Name = "ExtractorPin", Kind = Joint2DKind.Pin, BodyA = "Extractor", AnchorB = new Vector2(0.015f, 0.012f), MinLimit = -0.25f, MaxLimit = 0.25f });
                        _phys.Blueprint.Planes.Add(topPlane);
                        _phys.Load(_phys.Blueprint);
                        _activePlaneIdx = _phys.Blueprint.Planes.Count - 1;
                        SetStatus($"Added 2nd 2D Plane -> #{_activePlaneIdx}: {topPlane.Name} (multi-plane gun!)");
                    }
                }
                break;
            case "wb:reload":
                {
                    _phys.ReloadAndChamber();
                    // Also drop any engaged AutoEngageOnEmptyMag slide/bolt lock on reload
                    if (_phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count)
                    {
                        var plane = _phys.Blueprint.Planes[_activePlaneIdx];
                        var pst = _phys.PlaneStates[_activePlaneIdx];
                        for (int k = 0; k < plane.Blockers.Count; k++)
                            if (plane.Blockers[k].AutoEngageOnEmptyMag && pst.BlockerBodyIdx[k] >= 0)
                                InternalSimSolver.WriteMetric(ref pst.Bodies[pst.BlockerBodyIdx[k]], plane.Blockers[k].BlockerMetric, 0f);
                    }
                    SetStatus("Reloaded mag, chambered live round & dropped hold-open lock.");
                }
                break;
            case "wb:step-sim":
                _phys.WakeAll();
                StepArmsSimulation(0.00025f);
                SetStatus("Stepped 2D XPBD physics solver +0.25 ms (1 substep)");
                break;
            case "wb:spring-add":
                if (_phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count)
                {
                    var plane = _phys.Blueprint.Planes[_activePlaneIdx];
                    string targetBody = plane.Bodies.Count > 0 ? plane.Bodies[0].Name : string.Empty;
                    plane.Springs.Add(new Spring2D
                    {
                        Name = $"Spring{plane.Springs.Count + 1}",
                        BodyA = targetBody,
                        AnchorA = Vector2.Zero,
                        AnchorB = new Vector2(-0.08f, 0.055f),
                        Stiffness = 320f,
                        Damping = 2.0f,
                        FreeLength = 0.095f,
                        Diameter = 0.011f,
                        WireDiameter = 0.0013f,
                        Coils = 14f
                    });
                    _phys.Load(_phys.Blueprint);
                    _selectedPhysSpring = plane.Springs.Count - 1;
                    SetStatus($"Added live GPU Hooke Spring #{_selectedPhysSpring + 1} (Dia 11mm, Len 95mm) to '{targetBody}'!");
                }
                break;
            case "wb:spring-next":
                if (_phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count)
                {
                    var springs = _phys.Blueprint.Planes[_activePlaneIdx].Springs;
                    if (springs.Count > 0)
                    {
                        _selectedPhysSpring = (_selectedPhysSpring + 1) % springs.Count;
                        SetStatus($"Selected Spring2D '{springs[_selectedPhysSpring].Name}'");
                    }
                }
                break;
            case "wb:spring-bind":
                if (_phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count)
                {
                    var plane = _phys.Blueprint.Planes[_activePlaneIdx];
                    if (plane.Springs.Count > 0 && plane.Bodies.Count > 0)
                    {
                        _selectedPhysSpring = Math.Clamp(_selectedPhysSpring, 0, plane.Springs.Count - 1);
                        var sp = plane.Springs[_selectedPhysSpring];
                        int cur = plane.Bodies.FindIndex(b => b.Name == sp.BodyA);
                        sp.BodyA = plane.Bodies[(cur + 1) % plane.Bodies.Count].Name;
                        _phys.Load(_phys.Blueprint);
                        SetStatus($"Re-anchored Spring '{sp.Name}' -> Body '{sp.BodyA}'");
                    }
                }
                break;
            case "wb:spring-del":
                if (_phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count)
                {
                    var springs = _phys.Blueprint.Planes[_activePlaneIdx].Springs;
                    if (springs.Count > 0 && _selectedPhysSpring >= 0 && _selectedPhysSpring < springs.Count)
                    {
                        springs.RemoveAt(_selectedPhysSpring);
                        _selectedPhysSpring = Math.Min(_selectedPhysSpring, springs.Count - 1);
                        _phys.Load(_phys.Blueprint);
                        SetStatus("Removed Spring2D from 2D solver.");
                    }
                }
                break;
            case "wb:spring-dia-down": AdjustSelectedSpring(dDia: -0.002f); break;
            case "wb:spring-dia-up":   AdjustSelectedSpring(dDia:  0.002f); break;
            case "wb:spring-len-down": AdjustSelectedSpring(dLen: -0.010f); break;
            case "wb:spring-len-up":   AdjustSelectedSpring(dLen:  0.010f); break;
            case "wb:mech-add-part":
                if (_phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count)
                {
                    var plane = _phys.Blueprint.Planes[_activePlaneIdx];
                    int idx = plane.Bodies.Count + 1;
                    string bName = $"Slider{idx}";
                    plane.Bodies.Add(new RigidPart2D
                    {
                        Name = bName,
                        Mass = 0.04f,
                        StartPos = new Vector2(0.02f, 0.025f + (idx % 3) * 0.015f),
                        Color = new Vector4(0.45f, 0.90f, 1.0f, 1f),
                        Nodes = [new ContactNode2D { Label = "Node", LocalPos = Vector2.Zero, Radius = 0.005f, LayerMask = 0x3u }],
                        Shapes = [new ConvexPoly2D { Vertices = [new(-0.010f,-0.005f), new(0.010f,-0.005f), new(0.010f,0.005f), new(-0.010f,0.005f)] }]
                    });
                    plane.Joints.Add(new Joint2D
                    {
                        Name = $"{bName}Rail",
                        Kind = Joint2DKind.Rail,
                        BodyA = bName,
                        AnchorB = new Vector2(0.02f, 0.025f + (idx % 3) * 0.015f),
                        Axis = new Vector2(-1f, 0f),
                        MinLimit = -0.03f,
                        MaxLimit = 0.04f
                    });
                    _phys.Load(_phys.Blueprint);
                    SetStatus($"Added 2D Rail Body '{bName}' with interaction node — LMB drag it inside the cutaway!");
                }
                break;
            case "wb:mech-add-link":
                if (_phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count)
                {
                    var plane = _phys.Blueprint.Planes[_activePlaneIdx];
                    if (plane.Bodies.Count >= 2)
                    {
                        string blkBody = plane.Bodies[^1].Name;
                        string tgtBody = plane.Bodies[0].Name;
                        plane.Blockers.Add(new BlockerConstraint2D
                        {
                            Name = $"Lock{plane.Blockers.Count + 1}",
                            BlockerBody = blkBody,
                            BlockerMetric = MotionMetric2D.DeltaV,
                            ActiveMin = 0.002f,
                            ActiveMax = 0.040f,
                            TargetBody = tgtBody,
                            TargetMetric = MotionMetric2D.DeltaU,
                            BlockUpper = true,
                            LimitValue = -0.030f,
                            OneWayCatch = true,
                            VisualPos = plane.Bodies[^1].StartPos
                        });
                        _phys.Load(_phys.Blueprint);
                        SetStatus($"Added Blocker '{blkBody}' -> stops '{tgtBody}' forward travel past -30mm!");
                    }
                }
                break;
            case "wb:mech-cycle-link":
                if (_phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count)
                {
                    var plane = _phys.Blueprint.Planes[_activePlaneIdx];
                    if (plane.GasPorts.Count > 0)
                    {
                        var gp = plane.GasPorts[0];
                        gp.TriggerBulletZ = gp.TriggerBulletZ >= 0.30f ? 0.0f : gp.TriggerBulletZ + 0.06f;
                        gp.VisualPos = new Vector2((plane.Primer?.Position.X ?? 0.04f) + gp.TriggerBulletZ, 0.068f);
                        SetStatus($"Moved Gas Port '{gp.Name}' -> TriggerBulletZ = {gp.TriggerBulletZ * 1000f:0} mm down barrel!");
                    }
                    else if (plane.Bodies.Count > 0)
                    {
                        plane.GasPorts.Add(new GasPort2D
                        {
                            Name = "GasPort",
                            TriggerBulletZ = 0.14f,
                            TargetBody = plane.Bodies[0].Name,
                            ForceDir = new Vector2(-1f, 0f),
                            EffectiveArea = 0.00014f,
                            VisualPos = new Vector2(0.18f, 0.066f)
                        });
                        _phys.Load(_phys.Blueprint);
                        SetStatus($"Added Gas Port at 140mm -> drives '{plane.Bodies[0].Name}' once bullet passes!");
                    }
                }
                break;
            case "wb:mech-del-link":
                if (_activeWeaponDef != null)
                {
                    _phys.Load(InternalSimPresets.BuildFor(_activeWeaponDef.ID));
                    _activePlaneIdx = 0;
                    _triggerPulseTimer = 0f;
                    SetStatus($"Reset 2D internal physics solver for '{_activeWeaponDef.ID}'.");
                }
                break;
            case "wb:symmetry":
                _xrayMode = !_xrayMode;
                _xray.Enabled = _xrayMode;
                ApplyXrayToCustomParts();
                SetStatus(_xrayMode ? "See-Through X-Ray + Solid Internals & GPU Springs: ON" : "X-Ray: OFF");
                break;
            case "wb:slowmo":
                _slowMoIdx = (_slowMoIdx + 1) % SlowMoRates.Length;
                if (SlowMoRates[_slowMoIdx] == 0f) StepArmsSimulation(0.0005f);
                _uiDirty = true;
                break;
            case "wb:spine":
                _spineStyle = (ShellSpineStyle)(((int)_spineStyle + 1) % 4);
                _spineDirty = true;
                SetStatus($"Shell-Glue Spine: {_spineStyle}");
                break;
            case "wb:node-scale-down":
                if (_selectedSpineNode >= 0 && _selectedSpineNode < _spineNodes.Count)
                {
                    _spineNodes[_selectedSpineNode].Scale = Vector3.Max(_spineNodes[_selectedSpineNode].Scale * 0.85f, new Vector3(0.20f));
                    _spineDirty = true;
                    SetStatus($"Scaled Glue Ball #{_selectedSpineNode + 1} -> {_spineNodes[_selectedSpineNode].Scale:0.00} (press 2 for XYZ Gizmo)");
                }
                else SetStatus("Select a Glue Metaball first (or press 2 for 3D Transform Gizmo).");
                break;
            case "wb:node-scale-up":
                if (_selectedSpineNode >= 0 && _selectedSpineNode < _spineNodes.Count)
                {
                    if (_spineStyle == ShellSpineStyle.None) _spineStyle = ShellSpineStyle.Stamped;
                    _spineNodes[_selectedSpineNode].Scale = Vector3.Min(_spineNodes[_selectedSpineNode].Scale * 1.18f, new Vector3(6.0f));
                    _spineDirty = true;
                    SetStatus($"Scaled Glue Ball #{_selectedSpineNode + 1} -> {_spineNodes[_selectedSpineNode].Scale:0.00} (press 2 for XYZ Gizmo)");
                }
                else SetStatus("Select a Glue Metaball first (or press 2 for 3D Transform Gizmo).");
                break;
            case "wb:spine-blend-down":
                _spineBlend = Math.Clamp(_spineBlend - 0.003f, 0.006f, 0.065f);
                _spineDirty = true;
                SetStatus($"Shell-Glue Blend Radius -> {_spineBlend * 1000f:0} mm");
                break;
            case "wb:spine-blend-up":
                if (_spineStyle == ShellSpineStyle.None) _spineStyle = ShellSpineStyle.Stamped;
                _spineBlend = Math.Clamp(_spineBlend + 0.003f, 0.006f, 0.065f);
                _spineDirty = true;
                SetStatus($"Shell-Glue Blend Radius -> {_spineBlend * 1000f:0} mm");
                break;
            case "wb:spine-node-add":
                BeginGlueDrag();
                break;
            case "wb:clear-parts":
            case "wb:spine-node-clear":
                CancelPaletteDrag();
                _spineNodes.Clear();
                _selectedSpineNode = -1;
                foreach (var cp in _customParts) DespawnHierarchy(cp.Live);
                _customParts.Clear();
                _selectedCustomPart = -1;
                _spineDirty = true;
                SetStatus("Cleared all placed weapon parts.");
                break;
            case "wb:save":
                SaveCurrentWorkbenchItem();
                break;
            case "wb:save-map":
                SaveWorkbenchAsMapStamp();
                break;
            case "wb:advanced":
                _screens.Show("WeaponEditor");
                break;
            case "wb:close":
                _screens.Leave("EditorSelector");
                break;
        }
    }

    private void HandleInput()
    {
        if (!Input.IsKeyboardCapturedByUi)
        {
            if (Input.IsKeyPressedRaw(Key.Number1))
            {
                _gizmoMode = false;
                SetStatus("Tool: KSP Pick-Up / Place (1)");
            }
            else if (Input.IsKeyPressedRaw(Key.Number2))
            {
                _gizmoMode = true;
                CancelPaletteDrag();
                SetStatus("Tool: 3D Move/Scale/Rotate Gizmo (2) - drag cubes/ring to transform individual metaballs!");
            }
            else if (Input.IsKeyPressedRaw(Key.Escape))
            {
                if (_draggingGlue || _draggingPartIdx >= 0) { CancelPaletteDrag(); SetStatus("Cancelled placement."); }
                else HandleAction("wb:close");
            }
            else if (Input.IsKeyPressedRaw(Key.Delete) || Input.IsKeyPressedRaw(Key.Backspace))
            {
                if (_draggingGlue || _draggingPartIdx >= 0)
                {
                    CancelPaletteDrag();
                    SetStatus("Deleted held item.");
                }
                else if (_selectedCustomPart >= 0 && _selectedCustomPart < _customParts.Count)
                {
                    DespawnHierarchy(_customParts[_selectedCustomPart].Live);
                    _customParts.RemoveAt(_selectedCustomPart);
                    _selectedCustomPart = Math.Min(_selectedCustomPart, _customParts.Count - 1);
                    SetStatus("Removed custom weapon part.");
                }
                else if (_selectedSpineNode >= 0 && _selectedSpineNode < _spineNodes.Count)
                {
                    _spineNodes.RemoveAt(_selectedSpineNode);
                    _selectedSpineNode = Math.Min(_selectedSpineNode, _spineNodes.Count - 1);
                    _spineDirty = true;
                    SetStatus("Removed Glue metaball node.");
                }
            }
            else if (Input.IsKeyPressedRaw(Key.G) && _selectedCustomPart >= 0 && _selectedCustomPart < _customParts.Count)
            {
                PickUpCustomPartOntoCursor(_selectedCustomPart);
            }
            else if (Input.IsKeyPressedRaw(Key.X)) HandleAction("wb:symmetry");
            else if (Input.IsKeyPressedRaw(Key.Space))
                StepArmsSimulation(0.0005f);
            else if (_draggingGlue || _draggingPartIdx >= 0)
            {
                const float step = 15f * (MathF.PI / 180f);
                if (Input.IsKeyPressedRaw(Key.Q)) _dragGhostRot = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ,  step) * _dragGhostRot);
                if (Input.IsKeyPressedRaw(Key.E)) _dragGhostRot = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -step) * _dragGhostRot);
                if (Input.IsKeyPressedRaw(Key.W)) _dragGhostRot = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX,  step) * _dragGhostRot);
                if (Input.IsKeyPressedRaw(Key.S)) _dragGhostRot = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, -step) * _dragGhostRot);
                if (Input.IsKeyPressedRaw(Key.A)) _dragGhostRot = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY,  step) * _dragGhostRot);
                if (Input.IsKeyPressedRaw(Key.D)) _dragGhostRot = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, -step) * _dragGhostRot);
                if (Input.IsKeyPressedRaw(Key.R)) { _dragGhostRot = Quaternion.Identity; _dragGhostScale = Vector3.One; }
                if (Input.IsKeyPressedRaw(Key.LeftBracket) || Input.IsKeyPressedRaw(Key.Minus)) _dragGhostScale = Vector3.Max(_dragGhostScale * 0.85f, new Vector3(0.2f));
                if (Input.IsKeyPressedRaw(Key.RightBracket) || Input.IsKeyPressedRaw(Key.Equal)) _dragGhostScale = Vector3.Min(_dragGhostScale * 1.18f, new Vector3(5.0f));
            }
        }

        // Commit KSP-style palette drag when clicking in the 3D viewport
        if (_draggingGlue || _draggingPartIdx >= 0)
        {
            if (!Input.IsMouseCapturedByUi && Input.IsMouseButtonPressed(MouseButton.Left))
            {
                bool keepPlacing = Input.IsKeyDown(Key.ShiftLeft) || Input.IsKeyDown(Key.ShiftRight);
                CommitPaletteDrag(keepPlacing);
            }
            return;
        }

        // 1. 3D Gizmo ALWAYS runs FIRST (before 2D cutaway grab!) so dragging a part's arrows/rings/scale cubes is never stolen!
        bool gizmoUsed = false;
        if (_view.Camera.IsAlive() && _draggedLinkIndex < 0 && _draggedSimPart < 0)
        {
            if (_activeWeaponDef is { ProceduralSprings.Count: > 0 } && _selectedCustomPart < 0 && _gizmoMode &&
                _selectedSpring >= 0 && _selectedSpring < _activeWeaponDef.ProceduralSprings.Count)
            {
                var sp = _activeWeaponDef.ProceduralSprings[_selectedSpring];
                Vector3D<double> spPos = _view.Origin + sp.Start.ToDouble();
                Quaternion spRot = Quaternion.Identity;
                Vector3 spScl = Vector3.One;
                Vector3D<double> eye = _view.Camera.Get<TransformComponent>().Position;
                if (Gizmo.Update(ref spPos, ref spRot, ref spScl, eye, !Input.IsMouseCapturedByUi))
                {
                    gizmoUsed = true;
                    sp.Start = (spPos - _view.Origin).ToFloat();
                    if (spRot != Quaternion.Identity)
                    {
                        Vector3 rotatedAxis = Vector3.Transform(sp.Axis, spRot);
                        if (rotatedAxis.LengthSquared() > 1e-6f) sp.Axis = Vector3.Normalize(rotatedAxis);
                    }
                    _uiDirty = true;
                }
            }
            else if (_selectedCustomPart >= 0 && _selectedCustomPart < _customParts.Count)
            {
                var cp = _customParts[_selectedCustomPart];
                Vector3 localCenter = GetPartLocalCenter(cp);
                Vector3 worldCenterOffset = Vector3.Transform(localCenter * cp.Scale, cp.Rotation);
                Vector3D<double> gizmoPos = _view.Origin + (cp.Position + worldCenterOffset).ToDouble();
                Quaternion rot = cp.Rotation;
                Vector3 scl = cp.Scale;
                Vector3D<double> eye = _view.Camera.Get<TransformComponent>().Position;
                if (Gizmo.Update(ref gizmoPos, ref rot, ref scl, eye, !Input.IsMouseCapturedByUi))
                {
                    gizmoUsed = true;
                    cp.Rotation = rot;
                    cp.Scale = Vector3.Clamp(scl, new Vector3(0.15f), new Vector3(5.0f));
                    Vector3 newCenterOffset = Vector3.Transform(localCenter * cp.Scale, cp.Rotation);
                    cp.Position = (gizmoPos - _view.Origin).ToFloat() - newCenterOffset;
                    if (cp.Live.IsAlive() && cp.Live.Has<TransformComponent>())
                    {
                        ref var t = ref cp.Live.Get<TransformComponent>();
                        t.Position = _view.Origin + cp.Position.ToDouble();
                        t.Rotation = cp.Rotation;
                        t.Scale = cp.Scale;
                        t.WorldMatrix = t.LocalMatrix;
                    }
                    _uiDirty = true;
                }
            }
            else if (_selectedSpineNode >= 0 && _selectedSpineNode < _spineNodes.Count)
            {
                var node = _spineNodes[_selectedSpineNode];
                Vector3D<double> nodePos = _view.Origin + node.Position.ToDouble();
                Quaternion rot = Quaternion.Identity;
                Vector3 scl = node.Scale;
                Vector3D<double> eye = _view.Camera.Get<TransformComponent>().Position;
                if (Gizmo.Update(ref nodePos, ref rot, ref scl, eye, !Input.IsMouseCapturedByUi))
                {
                    gizmoUsed = true;
                    node.Position = (nodePos - _view.Origin).ToFloat();
                    node.Scale = Vector3.Clamp(scl, new Vector3(0.20f), new Vector3(6.0f));
                    _spineDirty = true;
                    _uiDirty = true;
                }
            }
        }

        // 2. Click ANY placed custom part (real 3D OBB raycast against mesh bounds!) or glue metaball node in 3D space:
        bool pickedCustom = false;
        if (!gizmoUsed && !Gizmo.Dragging && _draggedLinkIndex < 0 && _phys.GrabBody < 0 && !Input.IsMouseCapturedByUi && Input.IsMouseButtonPressed(MouseButton.Left))
        {
            float bestPx = 24f;
            int hitNode = -1;
            for (int i = 0; i < _spineNodes.Count; i++)
            {
                if (EditorViewport.TryProject(_view.Origin + _spineNodes[i].Position.ToDouble(), out var scr))
                {
                    float px = Vector2.Distance(scr, Input.MousePosition);
                    if (px < bestPx) { bestPx = px; hitNode = i; }
                }
            }

            int hitPart = -1;
            if (hitNode < 0 && _customParts.Count > 0 && EditorViewport.TryMouseRay(out var rayOriginW, out var rayDir))
            {
                Vector3 ro = (rayOriginW - _view.Origin).ToFloat();
                float bestT = float.MaxValue;
                for (int i = 0; i < _customParts.Count; i++)
                {
                    var cp = _customParts[i];
                    GetPartBounds(cp, out Vector3 bCenter, out Vector3 bSize);
                    Vector3 half = Vector3.Max(bSize * cp.Scale * 0.55f, new Vector3(0.025f));
                    Vector3 obbCenter = cp.Position + Vector3.Transform(bCenter * cp.Scale, cp.Rotation);
                    if (RayIntersectsObb(ro, rayDir, obbCenter, cp.Rotation, half, out float t) && t < bestT)
                    {
                        bestT = t;
                        hitPart = i;
                    }
                }
            }

            if (hitNode >= 0)
            {
                pickedCustom = true;
                if (_gizmoMode)
                {
                    _selectedSpineNode = hitNode;
                    _selectedCustomPart = -1;
                    SetStatus($"Selected Glue Metaball #{hitNode + 1} — drag XYZ cubes or outer ring to scale!");
                }
                else
                {
                    Vector3 savedScale = _spineNodes[hitNode].Scale;
                    _spineNodes.RemoveAt(hitNode);
                    _selectedSpineNode = -1;
                    _spineDirty = true;
                    BeginGlueDrag(savedScale);
                    SetStatus("Picked up Glue Metaball: LMB to re-stick, [ / ] to resize, click left palette or Del to delete.");
                }
            }
            else if (hitPart >= 0)
            {
                pickedCustom = true;
                if (_gizmoMode)
                {
                    _selectedCustomPart = hitPart;
                    _selectedSpineNode = -1;
                    _selectedSpring = -1;
                    SetStatus($"Selected {_customParts[hitPart].Label} — drag 3D Gizmo arrows to move/rotate/scale, G to pick up onto cursor, Del to remove.");
                }
                else
                {
                    PickUpCustomPartOntoCursor(hitPart);
                }
            }
        }

        // 3. Interactive Live 2D Cutaway Physics Grab (when not dragging Gizmo and didn't click a 3D weapon part)
        if (!gizmoUsed && !Gizmo.Dragging && !pickedCustom && _phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count)
        {
            var plane = _phys.Blueprint.Planes[_activePlaneIdx];
            var pst = _phys.PlaneStates[_activePlaneIdx];

            if (_phys.GrabBody >= 0)
            {
                if (!Input.IsMouseButtonDown(MouseButton.Left))
                {
                    _phys.GrabPlane = -1;
                    _phys.GrabBody = -1;
                }
                else if (TryRayToPlane2D(plane.Kind, plane.PlaneOffset, out Vector2 uv))
                {
                    _phys.GrabWorldTarget = uv;
                    _phys.WakeAll();
                    string bName = _phys.GrabBody < plane.Bodies.Count ? plane.Bodies[_phys.GrabBody].Name : "Part";
                    var bs = pst.Bodies[_phys.GrabBody];
                    _statusText = $"Dragging {bName}: dU={(bs.Pos.X - bs.HomePos.X) * 1000f:+0.0;-0.0;0.0}mm dV={(bs.Pos.Y - bs.HomePos.Y) * 1000f:+0.0;-0.0;0.0}mm Ang={(bs.Angle - bs.HomeAngle) * 57.3f:+0;-0;0}deg";
                    _uiDirty = true;
                }
            }
            else if (!Input.IsMouseCapturedByUi && Input.IsMouseButtonPressed(MouseButton.Left))
            {
                float bestPx = 28f;
                int hitBody = -1;
                Vector2 hitLocal = Vector2.Zero;
                for (int i = 0; i < plane.Bodies.Count && i < pst.Bodies.Length; i++)
                {
                    var def = plane.Bodies[i];
                    if (pst.Bodies[i].InvMass <= 0f && pst.Bodies[i].InvInertia <= 0f) continue;

                    Vector3D<double> cw = _view.Origin + FirearmXraySystem.PlaneToWeapon3D(plane.Kind, plane.PlaneOffset, pst.Bodies[i].Pos).ToDouble();
                    if (EditorViewport.TryProject(cw, out var scrC))
                    {
                        float px = Vector2.Distance(scrC, Input.MousePosition);
                        if (px < bestPx) { bestPx = px; hitBody = i; hitLocal = Vector2.Zero; }
                    }
                    for (int ni = 0; ni < def.Nodes.Count; ni++)
                    {
                        Vector2 nw = InternalSimSolver.ToWorld(pst, i, def.Nodes[ni].LocalPos);
                        Vector3D<double> nw3 = _view.Origin + FirearmXraySystem.PlaneToWeapon3D(plane.Kind, plane.PlaneOffset, nw).ToDouble();
                        if (EditorViewport.TryProject(nw3, out var scrN))
                        {
                            float px = Vector2.Distance(scrN, Input.MousePosition);
                            if (px < bestPx) { bestPx = px; hitBody = i; hitLocal = def.Nodes[ni].LocalPos; }
                        }
                    }
                }
                if (hitBody >= 0 && TryRayToPlane2D(plane.Kind, plane.PlaneOffset, out Vector2 startUv))
                {
                    _phys.GrabPlane = _activePlaneIdx;
                    _phys.GrabBody = hitBody;
                    _phys.GrabLocalPoint = InternalSimSolver.ToLocal(pst, hitBody, startUv);
                    _phys.GrabWorldTarget = startUv;
                    _selectedBodyIdx = hitBody;
                    _phys.WakeAll();
                    SetStatus($"Grabbed '{plane.Bodies[hitBody].Name}' — drag freely against rails, springs, contacts & locks!");
                }
            }
        }
    }

    private void DrawOverlay()
    {
        if (!_overlay.IsAlive() || !_view.Camera.IsAlive()) return;
        _view.BeginDots(_overlay);
        {
            // Draw canonical Receiver snap-socket markers so attachment points are always clear
            for (int r = 0; r < _customParts.Count; r++)
            {
                var rec = _customParts[r];
                if (!string.Equals(rec.PartType, "Receiver", StringComparison.Ordinal)) continue;
                for (int s = 0; s < CanonicalSockets.Length; s++)
                {
                    Vector3 worldM = rec.Position + Vector3.Transform(CanonicalSockets[s].LocalMarker, rec.Rotation);
                    _view.Pen.Point(_view.Origin + worldM.ToDouble(), HullColor, 7f);
                }
            }

            if (_draggingGlue || _draggingPartIdx >= 0)
            {
                Vector3D<double> dotPos = _view.Origin + (_dragSnappedToSocket ? _dragSnappedMarker : _dragGhostPos).ToDouble();
                _view.Pen.Point(dotPos, _dragSnappedToSocket ? SelectedColor : SpineWireColor, _dragSnappedToSocket ? 14f : 11f);
            }
            else if (_gizmoMode && _selectedCustomPart < 0 && _activeWeaponDef is { ProceduralSprings.Count: > 0 } &&
                     _selectedSpring >= 0 && _selectedSpring < _activeWeaponDef.ProceduralSprings.Count)
            {
                var sp = _activeWeaponDef.ProceduralSprings[_selectedSpring];
                Gizmo.Draw(_view.Pen, _view.Origin + sp.Start.ToDouble(), Quaternion.Identity, _view.Camera.Get<TransformComponent>().Position);
            }
            else if (_selectedCustomPart >= 0 && _selectedCustomPart < _customParts.Count)
            {
                var cp = _customParts[_selectedCustomPart];
                Vector3 gizmoCenter = cp.Position + Vector3.Transform(GetPartLocalCenter(cp) * cp.Scale, cp.Rotation);
                Gizmo.Draw(_view.Pen, _view.Origin + gizmoCenter.ToDouble(), cp.Rotation, _view.Camera.Get<TransformComponent>().Position);
            }

            if (_spineStyle != ShellSpineStyle.None && _spineNodes.Count > 0)
            {
                for (int i = 0; i < _spineNodes.Count; i++)
                {
                    Vector3D<double> np = _view.Origin + _spineNodes[i].Position.ToDouble();
                    _view.Pen.Point(np, i == _selectedSpineNode ? SelectedColor : SpineWireColor, i == _selectedSpineNode ? 12f : 8f);
                    if (i > 0) _view.Pen.Line(_view.Origin + _spineNodes[i - 1].Position.ToDouble(), np, SpineWireColor, 2.5f);
                }
                if (_gizmoMode && _selectedCustomPart < 0 && _selectedSpineNode >= 0 && _selectedSpineNode < _spineNodes.Count)
                    Gizmo.Draw(_view.Pen, _view.Origin + _spineNodes[_selectedSpineNode].Position.ToDouble(), Quaternion.Identity, _view.Camera.Get<TransformComponent>().Position);
            }

            // Hide all floating labels first, then place them directly beside each live 2D physical body inside the Receiver!
            for (int i = 0; i < _trackLabels.Length; i++)
                if (_trackLabels[i].IsAlive() && _trackLabels[i].Has<WidgetComponent>())
                    _trackLabels[i].Get<WidgetComponent>().Visible = false;
            if (_relCalloutLabel.IsAlive() && _relCalloutLabel.Has<WidgetComponent>())
                _relCalloutLabel.Get<WidgetComponent>().Visible = false;

            DrawInternalSimCutaway();
        }

        _view.EndDots();
    }

    private bool TryRayToPlane2D(SimPlaneKind kind, float planeOffset, out Vector2 uv)
    {
        uv = Vector2.Zero;
        if (!EditorViewport.TryMouseRay(out Vector3D<double> rayOriginW, out Vector3 rayDir)) return false;
        Vector3 ro = (rayOriginW - _view.Origin).ToFloat();
        Vector3 planeNormal = kind switch
        {
            SimPlaneKind.SideYZ  => Vector3.UnitX,
            SimPlaneKind.TopXZ   => Vector3.UnitY,
            SimPlaneKind.FrontXY => Vector3.UnitZ,
            _ => Vector3.UnitX
        };
        float denom = Vector3.Dot(rayDir, planeNormal);
        if (MathF.Abs(denom) < 1e-4f) return false;
        float t = (planeOffset - Vector3.Dot(ro, planeNormal)) / denom;
        if (t <= 0.01f || t > 10f) return false;
        Vector3 hit = ro + rayDir * t;
        uv = kind switch
        {
            SimPlaneKind.SideYZ  => new Vector2(hit.Z, hit.Y),
            SimPlaneKind.TopXZ   => new Vector2(hit.Z, hit.X),
            SimPlaneKind.FrontXY => new Vector2(hit.X, hit.Y),
            _ => new Vector2(hit.Z, hit.Y)
        };
        return true;
    }

    /// <summary>
    /// Renders the live multi-plane 2D internal rigid-body/particle physics solver directly inside the Receiver cutaway:
    /// Rails, Pins, Swinging Rods, Interaction Nodes, Blocker Locks (Slide Lock / Sear / Safety), Gas Ports,
    /// live moving Bullet, and active Contact Force arrows!
    /// </summary>
    private void DrawInternalSimCutaway()
    {
        if (_phys.Blueprint == null) return;
        int labelSlot = 0;

        for (int p = 0; p < _phys.Blueprint.Planes.Count && p < _phys.PlaneStates.Length; p++)
        {
            var plane = _phys.Blueprint.Planes[p];
            var pst = _phys.PlaneStates[p];
            bool activePlane = p == _activePlaneIdx;
            float alpha = activePlane ? 1.0f : 0.42f;
            Vector3D<double> W(Vector2 uv) => _view.Origin + FirearmXraySystem.PlaneToWeapon3D(plane.Kind, plane.PlaneOffset, uv).ToDouble();

            // 1. Kinematic Joints (Rails + hard stops, Pins, and Swinging Rods like M1911 BarrelLink!)
            for (int j = 0; j < plane.Joints.Count; j++)
            {
                var jt = plane.Joints[j];
                int ia = pst.JointBodyA[j], ib = pst.JointBodyB[j];
                if (jt.Kind == Joint2DKind.Rail)
                {
                    Vector2 axis = jt.Axis.LengthSquared() > 1e-6f ? Vector2.Normalize(jt.Axis) : new Vector2(-1f, 0f);
                    Vector2 origin = InternalSimSolver.ToWorld(pst, ib, jt.AnchorB);
                    Vector2 r0 = origin + axis * jt.MinLimit;
                    Vector2 r1 = origin + axis * jt.MaxLimit;
                    _view.Pen.Line(W(r0), W(r1), new Vector4(0.35f, 0.50f, 0.65f, alpha), 2.0f);
                    _view.Pen.Point(W(r0), new Vector4(0.50f, 0.65f, 0.80f, alpha), 5f);
                    _view.Pen.Point(W(r1), new Vector4(0.50f, 0.65f, 0.80f, alpha), 5f);
                }
                else if (jt.Kind == Joint2DKind.Pin)
                {
                    Vector2 pinPt = InternalSimSolver.ToWorld(pst, ib, jt.AnchorB);
                    _view.Pen.Point(W(pinPt), new Vector4(0.95f, 0.95f, 1.0f, alpha), 7f);
                }
                else if (jt.Kind == Joint2DKind.Rod)
                {
                    Vector2 wa = InternalSimSolver.ToWorld(pst, ia, jt.AnchorA);
                    Vector2 wb = InternalSimSolver.ToWorld(pst, ib, jt.AnchorB);
                    _view.Pen.Line(W(wa), W(wb), new Vector4(1.0f, 0.80f, 0.25f, alpha), 3.5f);
                    _view.Pen.Point(W(wa), SelectedColor, 6f);
                    _view.Pen.Point(W(wb), SelectedColor, 6f);
                }
            }

            // 2. Bodies: light silhouette outline + BRIGHT Particle Interaction Nodes (where parts actually touch!)
            for (int i = 0; i < plane.Bodies.Count && i < pst.Bodies.Length; i++)
            {
                var def = plane.Bodies[i];
                var bs = pst.Bodies[i];
                bool grabbed = _phys.GrabPlane == p && _phys.GrabBody == i;
                bool bound = pst.Overconstrained && pst.OverconstrainedBody == i;
                Vector4 col = bound ? new Vector4(1f, 0.18f, 0.18f, 1f)
                    : grabbed ? SelectedColor
                    : new Vector4(def.Color.X, def.Color.Y, def.Color.Z, alpha);
                float lw = grabbed || bound ? 3.5f : (activePlane ? 2.2f : 1.2f);

                // Draw silhouette polygons
                for (int s = 0; s < def.Shapes.Count; s++)
                {
                    var verts = def.Shapes[s].Vertices;
                    if (verts.Length < 2) continue;
                    for (int v = 0; v < verts.Length; v++)
                    {
                        Vector2 p0 = InternalSimSolver.ToWorld(pst, i, verts[v]);
                        Vector2 p1 = InternalSimSolver.ToWorld(pst, i, verts[(v + 1) % verts.Length]);
                        _view.Pen.Line(W(p0), W(p1), col, lw);
                    }
                }

                // Draw exact Particle Interaction Nodes (Striker, PinTail, CockCam, SlideLug, BarrelLug)
                for (int ni = 0; ni < def.Nodes.Count; ni++)
                {
                    var node = def.Nodes[ni];
                    Vector2 nw = InternalSimSolver.ToWorld(pst, i, node.LocalPos);
                    _view.Pen.Line(W(bs.Pos), W(nw), new Vector4(col.X, col.Y, col.Z, 0.55f * alpha), 1.5f);
                    _view.Pen.Point(W(nw), new Vector4(1.0f, 0.92f, 0.35f, alpha), 10f);
                }

                // Body center grab dot
                _view.Pen.Point(W(bs.Pos), col, grabbed ? 12f : 7f);

                // Floating in-place body label on the active plane!
                if (activePlane && labelSlot < _trackLabels.Length && _trackLabels[labelSlot].IsAlive() &&
                    EditorViewport.TryProject(W(bs.Pos), out var scr))
                {
                    var lbl = _trackLabels[labelSlot++];
                    if (lbl.Has<WidgetComponent>()) lbl.Get<WidgetComponent>().Visible = true;
                    if (lbl.Has<WidgetRectComponent>())
                        lbl.Get<WidgetRectComponent>().Position = new Vector2(scr.X + 10f, scr.Y - 12f);
                    string tag = bound ? " [BOUND!]" : grabbed ? " [GRAB]" : "";
                    SetText(lbl, $"{def.Name}{tag}");
                }
            }

            // 3. Conditional Blocker / Lock Constraints (Slide Lock, Bolt Catch, Hammer Sear, Safety!)
            for (int k = 0; k < plane.Blockers.Count && k < pst.BlockerActive.Length; k++)
            {
                var blk = plane.Blockers[k];
                bool active = pst.BlockerActive[k];
                bool blocking = pst.BlockerBlocking[k];
                Vector2 pt = blk.VisualPos.LengthSquared() > 1e-8f
                    ? blk.VisualPos
                    : (pst.BlockerBodyIdx[k] >= 0 ? pst.Bodies[pst.BlockerBodyIdx[k]].Pos : Vector2.Zero);
                Vector4 bCol = blocking ? new Vector4(1.0f, 0.18f, 0.18f, 1f)
                    : active ? new Vector4(1.0f, 0.72f, 0.18f, alpha)
                    : new Vector4(0.35f, 0.42f, 0.48f, 0.65f * alpha);
                _view.Pen.Point(W(pt), bCol, blocking ? 15f : (active ? 10f : 6f));
                if (blocking && pst.BlockerTargetIdx[k] >= 0)
                    _view.Pen.Arrow(W(pt), W(pst.Bodies[pst.BlockerTargetIdx[k]].Pos), bCol, 3.0f);
            }

            // 4. Barrel Bore, Primer, Gas Port & Live Moving Bullet!
            if (plane.Primer is { } pr)
            {
                Vector2 breech = pr.Position;
                Vector2 muzzle = breech + new Vector2(pr.BarrelLengthM, 0f);
                _view.Pen.Line(W(breech), W(muzzle), new Vector4(0.45f, 0.50f, 0.58f, 0.65f * alpha), 1.8f);
                _view.Pen.Point(W(breech), pst.ChamberLive ? new Vector4(0.95f, 0.78f, 0.22f, alpha) : new Vector4(0.40f, 0.44f, 0.50f, alpha), 8f);

                // Live accelerating bullet + chamber gas glow!
                if (pst.BulletInBarrel || pst.ChamberPressurePa > 500_000f)
                {
                    Vector2 bulletPos = breech + new Vector2(Math.Clamp(pst.BulletZ, 0f, pr.BarrelLengthM), 0f);
                    float glow = Math.Clamp(pst.ChamberPressurePa / MathF.Max(1f, pr.PeakPressurePa), 0.1f, 1f);
                    _view.Pen.Line(W(breech), W(bulletPos), new Vector4(1.0f, 0.55f, 0.12f, glow), 4.5f);
                    if (pst.BulletInBarrel)
                        _view.Pen.Point(W(bulletPos), new Vector4(1.0f, 0.95f, 0.45f, 1f), 12f);
                }
            }

            // Gas Ports (glow bright cyan/orange + force arrow into target body the instant BulletZ >= TriggerBulletZ!)
            for (int g = 0; g < plane.GasPorts.Count; g++)
            {
                var gp = plane.GasPorts[g];
                bool open = pst.ChamberPressurePa > 1000f && (gp.TriggerBulletZ <= 0f || pst.BulletZ >= gp.TriggerBulletZ);
                Vector4 gCol = open ? new Vector4(0.25f, 0.95f, 1.0f, 1f) : new Vector4(0.35f, 0.65f, 0.75f, 0.75f * alpha);
                _view.Pen.Point(W(gp.VisualPos), gCol, open ? 15f : 9f);
                if (pst.GasTargetBody[g] >= 0)
                {
                    Vector2 tgt = InternalSimSolver.ToWorld(pst, pst.GasTargetBody[g], gp.LocalPoint);
                    _view.Pen.Arrow(W(gp.VisualPos), W(tgt), gCol, open ? 3.8f : 1.4f);
                }
            }

            // 5. Active Physical Contact Force Arrows!
            for (int c = 0; c < pst.ContactCount; c++)
            {
                var ct = pst.Contacts[c];
                Vector2 tip = ct.Point + ct.Normal * 0.022f;
                Vector4 cCol = ct.IsBlocker ? new Vector4(1.0f, 0.22f, 0.22f, 1f) : new Vector4(1.0f, 0.90f, 0.20f, 1f);
                _view.Pen.Point(W(ct.Point), cCol, 8f);
                _view.Pen.Arrow(W(ct.Point), W(tip), cCol, 2.8f);
            }

            // 6. Active Mouse-Grab Spring Line
            if (_phys.GrabPlane == p && _phys.GrabBody >= 0 && _phys.GrabBody < pst.Bodies.Length)
            {
                Vector2 anchorW = InternalSimSolver.ToWorld(pst, _phys.GrabBody, _phys.GrabLocalPoint);
                _view.Pen.Line(W(anchorW), W(_phys.GrabWorldTarget), SelectedColor, 2.5f);
                _view.Pen.Point(W(_phys.GrabWorldTarget), LinkDragColor, 9f);
            }
        }
    }

    private void DrawWireBox(Vector3D<double> center, Quaternion rot, Vector3 half, Vector4 color, float width)
    {
        Vector3D<double> Corner(int i) => center + Vector3.Transform(new Vector3(
            (i & 1) != 0 ? half.X : -half.X,
            (i & 2) != 0 ? half.Y : -half.Y,
            (i & 4) != 0 ? half.Z : -half.Z), rot).ToDouble();
        for (int i = 0; i < 8; i++)
            for (int b = 1; b <= 4; b <<= 1)
                if ((i | b) != i) _view.Pen.Line(Corner(i), Corner(i | b), color, width);
    }

    private void RefreshUi()
    {
        _uiDirty = false;
        SetText(_statusLabel, _statusText);
        SetText(_secondaryLabel, "Pull Trigger");
        if (_rackBtn.IsAlive() && _rackBtn.Has<WidgetComponent>()) _rackBtn.Get<WidgetComponent>().Visible = true;
        SetText(_symmetryBtn, _xrayMode ? "X-Ray: ON" : "X-Ray: OFF");
        float rate = SlowMoRates[_slowMoIdx];
        SetText(_slowMoBtn, rate > 0f ? $"Sim Speed: {rate:0.##}x" : "Sim Speed: PAUSED");
        SetText(_toolBtn, _gizmoMode ? "Tool: 3D Socket Gizmo (2)" : "Tool: Sim Hand / Pick (1)");

        if (_phys.Blueprint != null && _activePlaneIdx < _phys.Blueprint.Planes.Count)
        {
            var plane = _phys.Blueprint.Planes[_activePlaneIdx];
            var pst = _phys.PlaneStates[_activePlaneIdx];

            if (plane.Springs.Count > 0)
            {
                _selectedPhysSpring = Math.Clamp(_selectedPhysSpring, 0, plane.Springs.Count - 1);
                var sp = plane.Springs[_selectedPhysSpring];
                SetText(_springStatsLabel, $"GPU Spring [{sp.Name}]: Dia {sp.Diameter * 1000f:0.0}mm | Len {sp.FreeLength * 1000f:0}mm -> {sp.BodyA}");
                if (_interaction.FocusedWidget != _springDiaInput) SetText(_springDiaInput, $"{sp.Diameter * 1000f:0.0}");
                if (_interaction.FocusedWidget != _springLenInput) SetText(_springLenInput, $"{sp.FreeLength * 1000f:0}");
            }
            else
            {
                SetText(_springStatsLabel, "GPU Springs: 0 | +Spring to add Hooke coil");
            }
            if (_interaction.FocusedWidget != _partScaleInput && _selectedCustomPart >= 0 && _selectedCustomPart < _customParts.Count)
            {
                var s = _customParts[_selectedCustomPart].Scale;
                SetText(_partScaleInput, MathF.Abs(s.X - s.Y) < 0.01f && MathF.Abs(s.Y - s.Z) < 0.01f
                    ? $"{s.X:0.##}" : $"{s.X:0.##},{s.Y:0.##},{s.Z:0.##}");
            }

            string stateStr = pst.Sleeping ? "SLEEPING (0ns)" : $"ACTIVE ({pst.ContactCount} contacts)";
            string gasStr = pst.ChamberPressurePa > 1000f ? $" | {pst.ChamberPressurePa / 1e6f:0}MPa | Bul:{pst.BulletZ * 1000f:0}mm" : "";
            string overStr = pst.Overconstrained ? " | BOUND!" : "";
            SetText(_relStatsLabel, $"Plane {_activePlaneIdx + 1}/{_phys.Blueprint.Planes.Count}: {plane.Name}");
            SetText(_summaryLabel, $"Chamber:{(pst.ChamberLive ? "Live" : pst.ChamberSpent ? "Spent" : "Empty")} Mag:{pst.MagRounds} | {stateStr}{gasStr}{overStr}");

            string eventsLine = pst.Events.Count > 0 ? string.Join(" > ", pst.Events.TakeLast(3)) : "LMB drag any part";
            SetText(_eventLogLabel, $"Events: {eventsLine}");
        }
        RefreshRelationsList();
    }

    private static string DescribeRelation(MechanismLink l) => l.Kind switch
    {
        MechanismLinkKind.Catch    => $"{l.Part} CAUGHT @{l.At * 1000f:0.0}mm until {l.By} {(l.Below ? "<" : ">=")} {l.Release * 1000f:0.0}mm",
        MechanismLinkKind.Push     => $"{l.Part} PUSHES {l.By} @{l.At * 1000f:0.0}mm (x{l.Ratio:0.0})",
        MechanismLinkKind.Pull     => $"{l.Part} PULLS {l.By} @{l.At * 1000f:0.0}mm (x{l.Ratio:0.0})",
        MechanismLinkKind.ShiftY   => $"{l.Part} SHIFTS {l.By} on Y @{l.At * 1000f:0.0}mm (x{l.Ratio:0.0})",
        MechanismLinkKind.Strike   => $"{l.Part} STRIKES primer (>={l.Speed:0.0}m/s)",
        MechanismLinkKind.Drive    => $"Gas DRIVES {l.Part} ({l.Impulse:0.0} Ns)",
        MechanismLinkKind.Eject    => $"{l.Part} EJECTS case @{l.At * 1000f:0.0}mm",
        MechanismLinkKind.Feed     => $"{l.Part} FEEDS round @{l.At * 1000f:0.0}mm",
        MechanismLinkKind.HoldOpen => $"{l.Part} HOLDS OPEN @{l.At * 1000f:0.0}mm (empty)",
        MechanismLinkKind.Index    => $"{l.By} INDEXES {l.Part} @{l.At * 1000f:0.0}mm",
        _ => $"{l.Kind}: {l.Part} -> {l.By}"
    };

    private void RefreshRelationsList()
    {
        if (_phys.Blueprint == null || _activePlaneIdx >= _phys.Blueprint.Planes.Count)
        {
            SetText(_relationsTitle, "2D SOLVER CONSTRAINTS");
            for (int i = 0; i < _relSlots.Length; i++)
                if (_relSlots[i].IsAlive() && _relSlots[i].Has<WidgetComponent>())
                    _relSlots[i].Get<WidgetComponent>().Visible = false;
            return;
        }

        var plane = _phys.Blueprint.Planes[_activePlaneIdx];
        var pst = _phys.PlaneStates[_activePlaneIdx];
        int totalRows = plane.Blockers.Count + plane.GasPorts.Count + plane.Joints.Count;
        SetText(_relationsTitle, $"2D SOLVER: {plane.Kind} ({plane.Bodies.Count}B {plane.Blockers.Count}L {plane.GasPorts.Count}G)");

        int row = 0;
        // 1. Clickable Blocker / Lock Constraints first (click to toggle Slide Lock / Bolt Catch / Safety!)
        for (int k = 0; k < plane.Blockers.Count && row < _relSlots.Length; k++, row++)
        {
            Entity w = _relSlots[row];
            if (!w.IsAlive()) continue;
            if (w.Has<WidgetComponent>()) w.Get<WidgetComponent>().Visible = true;
            var blk = plane.Blockers[k];
            string stTag = pst.BlockerBlocking[k] ? "[BLOCKING!]" : pst.BlockerActive[k] ? "[ARMED]" : "[CLEAR]";
            SetText(w, $"LOCK {blk.Name}: {blk.BlockerBody} -> {blk.TargetBody} {stTag}");
        }
        // 2. Gas Ports
        for (int g = 0; g < plane.GasPorts.Count && row < _relSlots.Length; g++, row++)
        {
            Entity w = _relSlots[row];
            if (!w.IsAlive()) continue;
            if (w.Has<WidgetComponent>()) w.Get<WidgetComponent>().Visible = true;
            var gp = plane.GasPorts[g];
            string gTag = (pst.ChamberPressurePa > 1000f && (gp.TriggerBulletZ <= 0f || pst.BulletZ >= gp.TriggerBulletZ)) ? "[OPEN!]" : $"@{gp.TriggerBulletZ * 1000f:0}mm";
            SetText(w, $"GAS {gp.Name} {gTag} -> {gp.TargetBody}");
        }
        // 3. Key Joints (Rods/Rails/Pins)
        for (int j = 0; j < plane.Joints.Count && row < _relSlots.Length; j++, row++)
        {
            Entity w = _relSlots[row];
            if (!w.IsAlive()) continue;
            if (w.Has<WidgetComponent>()) w.Get<WidgetComponent>().Visible = true;
            var jt = plane.Joints[j];
            SetText(w, $"{jt.Kind.ToString().ToUpperInvariant()} {jt.Name}: {jt.BodyA}");
        }
        for (; row < _relSlots.Length; row++)
            if (_relSlots[row].IsAlive() && _relSlots[row].Has<WidgetComponent>())
                _relSlots[row].Get<WidgetComponent>().Visible = false;
    }

    private void RebuildEntityBrowser()
    {
        _entityBrowserIndices.Clear();
        for (int i = 0; i < ArmsPresets.Length; i++)
        {
            bool archOk = string.Equals(_archetypeFilter, "All", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(ArmsPresets[i].Archetype, _archetypeFilter, StringComparison.OrdinalIgnoreCase)
                       || string.Equals(ArmsPresets[i].Archetype, "All", StringComparison.OrdinalIgnoreCase);
            if (archOk) _entityBrowserIndices.Add(i);
        }
        SetText(_entityBrowserTitle, $"WEAPONS [{_archetypeFilter.ToUpperInvariant()}]");
        for (int i = 0; i < _entitySlots.Length; i++)
        {
            Entity w = _entitySlots[i];
            if (!w.IsAlive()) continue;
            bool show = i < _entityBrowserIndices.Count;
            if (w.Has<WidgetComponent>()) w.Get<WidgetComponent>().Visible = show;
            if (show)
            {
                int pIdx = _entityBrowserIndices[i];
                string id = ArmsPresets[pIdx].Id;
                string name = id == "BlankWeapon" ? "+ Blank Weapon" : id;
                SetText(w, pIdx == _armsPresetIdx ? $"> {name}" : name);
            }
        }
    }

    private void RebuildWbBucketSlots()
    {
        _wbBucketIndices.Clear();
        for (int i = 0; i < WeaponPartPalette.Length; i++)
        {
            var p = WeaponPartPalette[i];
            bool archOk = string.Equals(_archetypeFilter, "All", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(p.Archetype, _archetypeFilter, StringComparison.OrdinalIgnoreCase);
            bool typeOk = string.Equals(_wbTypeFilter, "All", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(p.PartType, _wbTypeFilter, StringComparison.OrdinalIgnoreCase);
            bool factionOk = string.Equals(_wbFactionFilter, "All", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(p.Faction, _wbFactionFilter, StringComparison.OrdinalIgnoreCase);
            if (archOk && typeOk && factionOk) _wbBucketIndices.Add(i);
        }
        int totalPages = Math.Max(1, (_wbBucketIndices.Count + _wbSlots.Length - 1) / _wbSlots.Length);
        _wbPageIndex = Math.Clamp(_wbPageIndex, 0, totalPages - 1);
        SetText(_wbBucketTitle, $"{_archetypeFilter.ToUpperInvariant()} | {_wbTypeFilter.ToUpperInvariant()} ({_wbBucketIndices.Count}) {_wbPageIndex + 1}/{totalPages}");
        int start = _wbPageIndex * _wbSlots.Length;
        for (int s = 0; s < _wbSlots.Length; s++)
        {
            Entity w = _wbSlots[s];
            if (!w.IsAlive()) continue;
            int listIdx = start + s;
            bool show = listIdx < _wbBucketIndices.Count;
            if (w.Has<WidgetComponent>()) w.Get<WidgetComponent>().Visible = show;
            if (show)
            {
                var item = WeaponPartPalette[_wbBucketIndices[listIdx]];
                if (w.Has<WidgetImageComponent>())
                    w.Get<WidgetImageComponent>().Icon = $"mesh:{item.MeshPath}";
                SetText(w, string.Empty);
            }
        }
        _uiDirty = true;
    }

    private void UpdateHoverTooltip()
    {
        if (!_hoverTooltip.IsAlive() || !_hoverTooltip.Has<WidgetComponent>()) return;
        Entity hovered = _interaction.HoveredWidget;
        int hoveredSlot = -1;
        if (hovered.IsAlive())
        {
            for (int i = 0; i < _wbSlots.Length; i++)
                if (_wbSlots[i] == hovered) { hoveredSlot = i; break; }
        }
        int listIdx = hoveredSlot >= 0 ? _wbPageIndex * _wbSlots.Length + hoveredSlot : -1;
        if (listIdx < 0 || listIdx >= _wbBucketIndices.Count)
        {
            _hoverTooltip.Get<WidgetComponent>().Visible = false;
            return;
        }
        var item = WeaponPartPalette[_wbBucketIndices[listIdx]];
        _hoverTooltip.Get<WidgetComponent>().Visible = true;
        SetText(_tooltipTitle, item.Label);
        bool isFree = string.Equals(item.PartType, "Internal", StringComparison.OrdinalIgnoreCase);
        string hint = isFree ? "Click: Add standalone internal (free move/scale)" : "Click: Equip slot | Shift+Click: Free add";
        SetText(_tooltipSub, $"{item.PartType} | {item.Archetype} | {item.Faction}\n{hint}");
        if (_hoverTooltip.Has<WidgetRectComponent>())
        {
            Vector2 m = Input.MousePosition;
            float maxX = MathF.Max(100f, Input.FramebufferSize.X - 245f);
            float maxY = MathF.Max(60f, Input.FramebufferSize.Y - 72f);
            _hoverTooltip.Get<WidgetRectComponent>().Position = new Vector2(Math.Clamp(m.X + 16f, 8f, maxX), Math.Clamp(m.Y + 12f, 8f, maxY));
        }
    }

    /// <summary>
    /// Applies see-through X-Ray glass ONLY to the outer Receiver casing; ALL internals, magazines, barrels, sights,
    /// stocks, and grips remain 100% SOLID colored so internal working parts stand out clearly inside the casing!
    /// </summary>
    private void ApplyXrayToCustomParts()
    {
        for (int i = 0; i < _customParts.Count; i++)
        {
            var cp = _customParts[i];
            if (!cp.Live.IsAlive()) continue;
            ApplyMaterialToWeaponPartEntity(cp.Live, cp.PartType, cp.Label);
        }
    }

    private void ApplyMaterialToWeaponPartEntity(Entity ent, string partType, string label)
    {
        if (!ent.IsAlive()) return;
        bool isOuterCasing = string.Equals(partType, "Receiver", StringComparison.OrdinalIgnoreCase);
        bool isInternal = string.Equals(partType, "Internal", StringComparison.OrdinalIgnoreCase);
        bool isMag = string.Equals(partType, "Mag", StringComparison.OrdinalIgnoreCase);

        MaterialSlot primary;
        if (_xrayMode && isOuterCasing)
        {
            primary = FirearmXraySystem.GhostOuterShell;
        }
        else if (isInternal)
        {
            // Distinct crisp SOLID colors by internal role (never translucent!)
            bool isAccent = label.Contains("Hammer", StringComparison.OrdinalIgnoreCase)
                         || label.Contains("Trigger", StringComparison.OrdinalIgnoreCase)
                         || label.Contains("Sear", StringComparison.OrdinalIgnoreCase)
                         || label.Contains("Disconnector", StringComparison.OrdinalIgnoreCase)
                         || label.Contains("Safety", StringComparison.OrdinalIgnoreCase)
                         || label.Contains("Selector", StringComparison.OrdinalIgnoreCase);
            bool isCopper = label.Contains("Pin", StringComparison.OrdinalIgnoreCase)
                         || label.Contains("Gas", StringComparison.OrdinalIgnoreCase)
                         || label.Contains("Extractor", StringComparison.OrdinalIgnoreCase)
                         || label.Contains("Ejector", StringComparison.OrdinalIgnoreCase)
                         || label.Contains("Link", StringComparison.OrdinalIgnoreCase);
            primary = isAccent
                ? new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.88f, 0.54f, 0.18f), new Vector3(0.70f, 0.42f, 0.14f), new Vector3(0.95f, 0.66f, 0.28f))
                : isCopper
                    ? new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.78f, 0.36f, 0.26f), new Vector3(0.60f, 0.26f, 0.18f), new Vector3(0.88f, 0.48f, 0.36f))
                    : new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.68f, 0.74f, 0.82f), new Vector3(0.52f, 0.58f, 0.66f), new Vector3(0.82f, 0.88f, 0.94f));
        }
        else if (isMag)
        {
            primary = new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.28f, 0.34f, 0.40f), new Vector3(0.20f, 0.24f, 0.30f), new Vector3(0.38f, 0.44f, 0.52f));
        }
        else
        {
            primary = new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.24f, 0.27f, 0.31f), new Vector3(0.18f, 0.20f, 0.24f), new Vector3(0.32f, 0.35f, 0.40f));
        }

        // Only slot 0 of an outer Receiver casing is ever Glass; slots 1..3 are always SOLID metal!
        List<MaterialSlot> slots = [primary, FirearmXraySystem.SolidInternalSteel, new MaterialSlot(SurfaceMaterial.Metal, new Vector3(0.22f, 0.24f, 0.27f), new Vector3(0.16f, 0.18f, 0.20f), new Vector3(0.30f, 0.32f, 0.36f)), FirearmXraySystem.SolidInternalAccent];
        if (ent.Has<MaterialComponent>())
            ent.Get<MaterialComponent>().Slots = slots;
        else
            AddComponent(ent, new MaterialComponent { Slots = slots });
    }

    private void GetPartBounds(PlacedWeaponPart cp, out Vector3 center, out Vector3 size)
    {
        if (_icons.TryGetMeshBounds(cp.MeshPath, out center, out size)) return;
        center = PartPickOffset(cp.PartType);
        size = new Vector3(0.08f, 0.08f, 0.16f);
    }

    private Vector3 GetPartLocalCenter(PlacedWeaponPart cp)
    {
        GetPartBounds(cp, out Vector3 center, out _);
        return center;
    }

    private void PickUpCustomPartOntoCursor(int idx)
    {
        if (idx < 0 || idx >= _customParts.Count) return;
        var cp = _customParts[idx];
        int palIdx = Array.FindIndex(WeaponPartPalette, w => string.Equals(w.MeshPath, cp.MeshPath, StringComparison.OrdinalIgnoreCase));
        if (palIdx < 0)
        {
            _selectedCustomPart = idx;
            _gizmoMode = true;
            SetStatus($"Selected imported part '{cp.Label}' — drag 3D Gizmo arrows to move/rotate/scale!");
            return;
        }
        Quaternion savedRot = cp.Rotation;
        Vector3 savedScale = cp.Scale;
        DespawnHierarchy(cp.Live);
        _customParts.RemoveAt(idx);
        _selectedCustomPart = -1;
        BeginPartDrag(palIdx, savedScale);
        _dragGhostRot = savedRot;
        SetStatus($"Picked up {cp.Label}: move to reposition (snaps to Receiver sockets, Alt = free), LMB to place, Del to delete.");
    }

    private static bool RayIntersectsObb(Vector3 rayOrigin, Vector3 rayDir, Vector3 boxCenter, Quaternion boxRot, Vector3 halfExtents, out float hitT)
    {
        hitT = 0f;
        Quaternion invRot = Quaternion.Inverse(boxRot);
        Vector3 localO = Vector3.Transform(rayOrigin - boxCenter, invRot);
        Vector3 localD = Vector3.Transform(rayDir, invRot);
        float tMin = 0.01f, tMax = float.MaxValue;
        for (int axis = 0; axis < 3; axis++)
        {
            float o = axis == 0 ? localO.X : axis == 1 ? localO.Y : localO.Z;
            float d = axis == 0 ? localD.X : axis == 1 ? localD.Y : localD.Z;
            float h = axis == 0 ? halfExtents.X : axis == 1 ? halfExtents.Y : halfExtents.Z;
            if (MathF.Abs(d) < 1e-6f) { if (o < -h || o > h) return false; continue; }
            float invD = 1f / d;
            float t1 = (-h - o) * invD, t2 = (h - o) * invD;
            if (t1 > t2) (t1, t2) = (t2, t1);
            if (t1 > tMin) tMin = t1;
            if (t2 < tMax) tMax = t2;
            if (tMin > tMax) return false;
        }
        hitT = tMin;
        return true;
    }

    private string ReadLiveName()
    {
        string raw = _weaponNameInput.IsAlive() && _weaponNameInput.Has<WidgetTextComponent>()
            ? _weaponNameInput.Get<WidgetTextComponent>().Text ?? string.Empty
            : _customWeaponName;
        string clean = SanitizeId(raw);
        if (clean.Length == 0) clean = _activeWeaponDef?.ID ?? "CustomWeapon";
        _customWeaponName = clean;
        return clean;
    }

    private static string SanitizeId(string raw)
    {
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (char c in raw.Trim())
            if (char.IsLetterOrDigit(c) || c == '_' || c == '-') sb.Append(c);
            else if (c == ' ') sb.Append('_');
        return sb.ToString();
    }

    private static bool TryParseScale(string raw, out Vector3 scale)
    {
        scale = Vector3.One;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var parts = raw.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (parts.Length == 1 && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, inv, out float u) && u > 0f)
        {
            scale = new Vector3(u);
            return true;
        }
        if (parts.Length >= 3
            && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, inv, out float sx) && sx > 0f
            && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, inv, out float sy) && sy > 0f
            && float.TryParse(parts[2], System.Globalization.NumberStyles.Float, inv, out float sz) && sz > 0f)
        {
            scale = new Vector3(sx, sy, sz);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Exterior slots swap cleanly onto the Receiver (or hold Shift for free multi-part kitbashing);
    /// Internal parts ALWAYS spawn independently so you can freely remix bolts, slides, hammers, triggers, pins &amp; gas tubes!
    /// </summary>
    private void EquipSingleSlotPart(int paletteIdx)
    {
        if (paletteIdx < 0 || paletteIdx >= WeaponPartPalette.Length) return;
        CancelPaletteDrag();
        var spec = WeaponPartPalette[paletteIdx];
        bool isInternal = string.Equals(spec.PartType, "Internal", StringComparison.OrdinalIgnoreCase);
        bool freeAdd = isInternal || Input.IsKeyDownRaw(Key.ShiftLeft) || Input.IsKeyDownRaw(Key.ShiftRight);

        Vector3 anchorPos = Vector3.Zero;
        Quaternion anchorRot = Quaternion.Identity;
        for (int i = 0; i < _customParts.Count; i++)
        {
            if (string.Equals(_customParts[i].PartType, "Receiver", StringComparison.Ordinal))
            {
                anchorPos = _customParts[i].Position;
                anchorRot = _customParts[i].Rotation;
                break;
            }
        }

        if (!freeAdd)
        {
            // Remove any previous part occupying this same exterior slot
            for (int i = _customParts.Count - 1; i >= 0; i--)
            {
                if (string.Equals(_customParts[i].PartType, spec.PartType, StringComparison.Ordinal))
                {
                    DespawnHierarchy(_customParts[i].Live);
                    _customParts.RemoveAt(i);
                }
            }
        }

        Entity live = SpawnEntity();
        AddComponent(live, new TransformComponent { Position = _view.Origin + anchorPos.ToDouble(), Rotation = anchorRot, Scale = Vector3.One });
        AddComponent(live, new LoadMeshComponent { MeshPath = spec.MeshPath });
        _customParts.Add(new PlacedWeaponPart
        {
            Label = spec.Label,
            PartType = spec.PartType,
            MeshPath = spec.MeshPath,
            Position = anchorPos,
            Rotation = anchorRot,
            Scale = Vector3.One,
            Live = live
        });
        _selectedCustomPart = _customParts.Count - 1;
        _selectedSpring = -1;
        _gizmoMode = true;
        ApplyXrayToCustomParts();
        SetStatus(isInternal
            ? $"Added solid Internal '{spec.Label}' — drag 3D Gizmo arrows to move/rotate/scale, G to pick up onto cursor!"
            : $"Equipped [{spec.Faction}] {spec.Label} into {spec.PartType} slot — drag 3D Gizmo arrows to adjust, G to pick up onto cursor.");
    }

    /// <summary>Scans Assets/Models/Weapons/**/*.glb and imports a custom user-modeled .glb into the active slot with 3D Gizmo ready for socket placement!</summary>
    private void ImportNextCustomGlb()
    {
        if (_importedGlbPaths.Count == 0)
        {
            string baseDir = Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Models", "Weapons"))
                ? Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Models", "Weapons")
                : Path.Combine(AppContext.BaseDirectory, "Assets", "Models", "Weapons");
            if (Directory.Exists(baseDir))
            {
                foreach (var f in Directory.GetFiles(baseDir, "*.glb", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(Directory.GetCurrentDirectory(), f).Replace('\\', '/');
                    _importedGlbPaths.Add(rel);
                }
            }
        }
        if (_importedGlbPaths.Count == 0) { SetStatus("No .glb files found under Assets/Models/Weapons."); return; }

        string meshPath = _importedGlbPaths[_importGlbCursor % _importedGlbPaths.Count];
        _importGlbCursor++;
        string slot = string.Equals(_wbTypeFilter, "All", StringComparison.Ordinal) ? "Internal" : _wbTypeFilter;
        string label = Path.GetFileNameWithoutExtension(meshPath);

        Entity live = SpawnEntity();
        AddComponent(live, new TransformComponent { Position = _view.Origin, Rotation = Quaternion.Identity, Scale = Vector3.One });
        AddComponent(live, new LoadMeshComponent { MeshPath = meshPath });
        _customParts.Add(new PlacedWeaponPart
        {
            Label = label,
            PartType = slot,
            MeshPath = meshPath,
            Position = Vector3.Zero,
            Rotation = Quaternion.Identity,
            Scale = Vector3.One,
            Live = live
        });
        _selectedCustomPart = _customParts.Count - 1;
        _selectedSpring = -1;
        _gizmoMode = true;
        SetStatus($"Imported '{label}.glb' -> Slot:{slot} [{_archetypeFilter}]. Drag 3D Gizmo to set its Mount/Pivot Socket!");
    }

    private void AdjustSelectedSpring(float dDia = 0f, float dLen = 0f)
    {
        if (_phys.Blueprint == null || _activePlaneIdx >= _phys.Blueprint.Planes.Count) return;
        var springs = _phys.Blueprint.Planes[_activePlaneIdx].Springs;
        if (springs.Count == 0)
        {
            SetStatus("No Spring2D selected (+ Spring to add one).");
            return;
        }
        _selectedPhysSpring = Math.Clamp(_selectedPhysSpring, 0, springs.Count - 1);
        var sp = springs[_selectedPhysSpring];
        if (dDia != 0f) sp.Diameter = Math.Clamp(sp.Diameter + dDia, 0.003f, 0.060f);
        if (dLen != 0f) sp.FreeLength = Math.Clamp(sp.FreeLength + dLen, 0.010f, 0.350f);
        _phys.WakeAll();
        SetStatus($"GPU Spring '{sp.Name}': Dia={sp.Diameter * 1000f:0.0}mm | FreeLen={sp.FreeLength * 1000f:0}mm | k={sp.Stiffness:0} N/m");
    }

    private void SetStatus(string text)
    {
        _statusText = text;
        _uiDirty = true;
        LogInfo(text);
    }

    private static Vector3 PartPickOffset(string partType) => partType switch
    {
        "Stock"    => new Vector3(0f,  0.020f, -0.290f),
        "Grip"     => new Vector3(0f, -0.065f, -0.105f),
        "Sight"    => new Vector3(0f,  0.125f,  0.015f),
        "Barrel"   => new Vector3(0f,  0.048f,  0.340f),
        _          => new Vector3(0f,  0.045f,  0.000f),
    };

    private static string FTag(int i) => i switch { 0 => "FR", 1 => "TE", _ => "RS" };

    private static void SetText(Entity w, string text)
    {
        if (w.IsAlive() && w.Has<WidgetTextComponent>()) w.Get<WidgetTextComponent>().Text = text;
    }
}
