using System.Globalization;
using System.Numerics;
using System.Text;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Procedural;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Admin;
using Asswipe.Client.Systems.Maps;
using Asswipe.Client.Systems.Spawning;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Craft;
using Asswipe.Shared.Editor;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Interaction;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Weapons;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Editor;

/// <summary>
/// Overhauled Factory Floor (KSP-style VAB / Hangar & Station Builder):
/// - Unified catalog of ALL vehicle, aircraft, tank, mech, structural grid block, ring station, station console/machine,
///   furniture, and pipe parts in the engine.
/// - Two-column left Parts Chooser (vertical Category rail + 2-column paged Part grid with faction filter).
/// - KSP-style defined attach-node snapping (glowing green snap balls) PLUS seamless free radial/3D placement outside snap points.
/// - Symmetry modes (1x / 2x Mirror / 3x-6x Radial on Z-Ship or Y-Tower axis) with automatic dead-center & overlap deduplication
///   so identical overlapping pieces collapse cleanly into one.
/// </summary>
public sealed class FactoryFloorSystem : EntitySystem, ISpawnTarget
{
    [Dependency] private UiScreenSystem _screens = default!;
    [Dependency] private SinglePlayerSystem _singlePlayer = default!;
    [Dependency] private MapBrushSystem _brushes = default!;
    [Dependency] private VulkanMeshManager _meshes = default!;
    [Dependency] private SpawnMenuSystem _spawnMenu = default!;
    [Dependency] private AdminGhostSystem _ghosts = default!;
    [Dependency] private EntityIconSystem _icons = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;
    [Dependency] private Asswipe.Shared.Systems.Craft.CraftInteriorSystem _craftInterior = default!;

    public const string ScreenId = "FactoryFloor";

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -58;

    private enum SymmetryMode
    {
        Single = 0,
        Mirror2 = 1,
        Radial3 = 2,
        Radial4 = 3,
        Radial6 = 4
    }

    private enum PartKind : byte
    {
        Entity = 0,
        Metaball = 1
    }

    private sealed class CatalogPart
    {
        public string Id = string.Empty;
        public string Label = string.Empty;
        public string Bucket = "Utility";
        public string Faction = "Civil";
        public PartKind Kind = PartKind.Entity;
        public bool IsGridPiece;
        public float Mass;
        public float Thrust;
        public float Lift;
        public Vector3 VisualSize = Vector3.One;
        /// <summary>Actual local-space center of the part's mesh/boxes before user scaling (eliminates snap offset drift).</summary>
        public Vector3 LocalCenter = Vector3.Zero;
        /// <summary>Intrinsic Transform.Scale of the underlying entity/cube before multiplying by UserScale.</summary>
        public Vector3 BaseProtoScale = Vector3.One;
        public bool HasMeshModel;
        public Vector4 Color = new(0.55f, 0.58f, 0.62f, 1f);
        public string? MirrorPairId;
        public List<SnapSocketDef> Nodes = new();
    }

    private sealed class PlacedPart
    {
        public int PartId;
        /// <summary>Stable <see cref="PartId"/> of the parent part this piece was stuck/snapped onto (-1 = root on hangar floor).</summary>
        public int ParentPartId = -1;
        public string ProtoId = string.Empty;
        public int CatalogIndex;
        public PartKind Kind;
        public bool IsGridPiece;
        public Vector3 Position;
        public Quaternion Rotation = Quaternion.Identity;
        /// <summary>Final TransformComponent.Scale applied to Live (= BaseProtoScale * UserScale, with X sign if mirrored generically).</summary>
        public Vector3 Scale = Vector3.One;
        /// <summary>User-controlled scale multiplier (1,1,1 = native part size). Snap nodes and OBBs scale purely by this!</summary>
        public Vector3 UserScale = Vector3.One;
        public bool MirroredX;
        public Vector3 BaseVisualSize = Vector3.One;
        public Entity Live = Entity.Null;
        public int SymmetryGroupId;
        public SymmetryMode Symmetry;
        public int SymmetrySlot;
        public float MassKg = 120f;
        public float ThrustN;
        public float LiftN;
    }

    /// <summary>Descendant child captured during a KSP-style cascading sub-assembly pick-up.</summary>
    private sealed class HeldChildSubpart
    {
        public int OldPartId;
        public int OldParentPartId;
        public int CatalogIndex;
        public string ProtoId = string.Empty;
        public Vector3 RelPosition;
        public Quaternion RelRotation = Quaternion.Identity;
        public Vector3 UserScale = Vector3.One;
        public bool MirroredX;
        public Entity GhostEntity = Entity.Null;
    }

    // Curated vehicle, aircraft, tank, mech, station, and utility entity parts (augmented dynamically with ALL BlockPrototypes & PipePartPrototypes!)
    private static readonly (string Id, string Label, string Bucket, string Faction, float Mass, float Thrust, float Lift, Vector3 Size, Vector4 Color, bool IsGrid, string? MirrorPair)[] CuratedEntities =
    [
        // Cockpits & Helms
        ("PlaneCockpit",          "Cockpit Canopy",         "Cockpit", "Civil",      180f,     0f,   120f, new(1.15f, 0.85f, 1.80f), new(0.26f, 0.34f, 0.42f, 1f), false, null),
        ("PilotChair",            "Pilot Seat",             "Cockpit", "Civil",       45f,     0f,     0f, new(0.65f, 0.95f, 0.65f), new(0.32f, 0.26f, 0.20f, 1f), false, null),
        ("CarConsole",            "Vehicle Console",        "Cockpit", "Industrial",  60f,     0f,     0f, new(0.75f, 1.05f, 0.55f), new(0.28f, 0.30f, 0.34f, 1f), false, null),
        ("ShipHelm",              "Ship Bridge Helm",       "Cockpit", "Industrial", 110f,     0f,     0f, new(0.95f, 1.25f, 0.80f), new(0.22f, 0.32f, 0.44f, 1f), false, null),

        // Wings & Control Surfaces
        ("PlaneWingMain",         "Main Airfoil Wing",      "Wings",   "Civil",      140f,     0f,  2600f, new(2.90f, 0.14f, 1.35f), new(0.68f, 0.72f, 0.76f, 1f), false, null),
        ("PlaneWingDelta",        "Swept Delta Wing",       "Wings",   "Civil",      165f,     0f,  3100f, new(2.40f, 0.12f, 2.20f), new(0.42f, 0.48f, 0.56f, 1f), false, null),
        ("PlaneTailHorizontal",   "Tail Stabilizer",        "Wings",   "Civil",       65f,     0f,   950f, new(1.90f, 0.10f, 0.72f), new(0.62f, 0.66f, 0.70f, 1f), false, null),
        ("PlaneTailVertical",     "Tail Fin Rudder",        "Wings",   "Civil",       55f,     0f,   450f, new(0.10f, 1.35f, 0.95f), new(0.58f, 0.62f, 0.68f, 1f), false, null),

        // Engines & Thrusters
        ("PlanePropEngine",       "Propeller Engine",       "Engine",  "Civil",      210f,  9500f,     0f, new(0.62f, 0.62f, 0.90f), new(0.24f, 0.26f, 0.28f, 1f), false, null),
        ("PlaneJetEngine",        "Turbojet Nacelle",       "Engine",  "Civil",      290f, 18500f,     0f, new(0.56f, 0.56f, 1.45f), new(0.20f, 0.24f, 0.30f, 1f), false, null),
        ("ShipRocketThruster",    "Vacuum Rocket",          "Engine",  "Industrial", 340f, 28000f,     0f, new(0.75f, 0.75f, 1.35f), new(0.28f, 0.30f, 0.36f, 1f), false, null),
        ("HoverPadUnit",          "Hover Lift Pad",         "Engine",  "Industrial", 190f,   400f,   950f, new(0.95f, 0.35f, 0.95f), new(0.25f, 0.58f, 0.82f, 1f), false, null),
        ("EngineUnit",            "Vehicle Engine",         "Engine",  "Civil",      220f,  4200f,     0f, new(0.80f, 0.65f, 0.95f), new(0.32f, 0.34f, 0.38f, 1f), false, null),

        // Sprocket-style Creased Hull Cages & Continuous Structural Frames (hollow interiors, metric UV2, UV1 painting)
        ("CraftHullPlate",        "Armor Plate (Hull)",     "Armor",   "Civil",      140f,     0f,     0f, new(1.80f, 0.10f, 1.40f), new(0.28f, 0.31f, 0.24f, 1f), false, null),
        ("CraftHullShermanWelded","Sherman M4A3 Hull",      "Armor",   "Military",  5400f,     0f,     0f, new(2.62f, 1.42f, 5.45f), new(0.26f, 0.30f, 0.22f, 1f), false, null),
        ("CraftHullShermanCast",  "Sherman M4A1 Cast Hull", "Armor",   "Military",  5600f,     0f,     0f, new(2.62f, 1.42f, 5.45f), new(0.24f, 0.27f, 0.21f, 1f), false, null),
        ("CraftHullShermanTurret","Sherman Cast Turret",    "Armor",   "Military",  1650f,     0f,     0f, new(1.90f, 0.92f, 2.20f), new(0.24f, 0.27f, 0.21f, 1f), false, null),
        ("CraftShermanTurretAssembly","Sherman Turret + 75mm","Armor", "Military",  2480f,     0f,     0f, new(1.95f, 0.95f, 4.40f), new(0.24f, 0.27f, 0.21f, 1f), false, null),
        ("CraftHullPlaneSmooth",  "Fuselage (Smooth)",      "Cockpit", "Civil",      420f,     0f,   280f, new(1.70f, 1.50f, 7.60f), new(0.60f, 0.64f, 0.68f, 1f), false, null),
        ("CraftHullPlaneHard",    "Fuselage (Hard Chine)",  "Cockpit", "Industrial", 460f,     0f,   240f, new(1.70f, 1.50f, 7.60f), new(0.32f, 0.38f, 0.44f, 1f), false, null),
        ("CraftHullBoat",         "V-Hull Boat Body",       "Chassis", "Civil",      980f,     0f,     0f, new(2.80f, 1.35f, 8.20f), new(0.42f, 0.29f, 0.16f, 1f), false, null),
        ("CraftHullStationRing",  "Hollow Station Ring",    "Ring",    "Industrial",9500f,     0f,     0f, new(27.0f, 3.40f, 27.0f), new(0.36f, 0.40f, 0.46f, 1f), false, null),
        ("CraftFrameChassis",     "Frame Chassis Truss",    "Chassis", "Civil",      180f,     0f,     0f, new(1.90f, 0.75f, 3.80f), new(0.22f, 0.24f, 0.28f, 1f), false, null),
        ("CraftFramePole",        "Structural Beam Pole",   "Chassis", "Civil",       24f,     0f,     0f, new(0.16f, 0.16f, 1.50f), new(0.28f, 0.30f, 0.34f, 1f), false, null),
        ("CraftHatchCollar",      "Alt-Drag Armored Hatch", "Armor",   "Civil",       65f,     0f,     0f, new(0.75f, 0.12f, 0.75f), new(0.30f, 0.33f, 0.26f, 1f), false, null),
        ("ExteriorCameraPod",     "Exterior Camera Pod",    "Cockpit", "Industrial",   6f,     0f,     0f, new(0.18f, 0.14f, 0.24f), new(0.18f, 0.22f, 0.28f, 1f), false, null),
        ("InteriorViewScreen",    "Interior Viewscreen",    "Cockpit", "Industrial",  12f,     0f,     0f, new(0.42f, 0.28f, 0.05f), new(0.10f, 0.32f, 0.24f, 1f), false, null),
        ("CraftTrackUnit",        "Procedural Tank Track",  "Chassis", "Military",   620f,  1200f,     0f, new(0.48f, 0.92f, 4.40f), new(0.22f, 0.23f, 0.24f, 1f), false, null),
        ("CraftWheelUnit",        "Procedural Wheel Unit",  "Chassis", "Civil",       58f,   350f,     0f, new(0.30f, 0.88f, 0.88f), new(0.18f, 0.19f, 0.21f, 1f), false, null),
        ("CraftWingUnit",         "Procedural Airfoil Wing","Wings",   "Civil",      145f,     0f,  2900f, new(3.40f, 0.22f, 1.65f), new(0.60f, 0.64f, 0.68f, 1f), false, null),

        // Armor & Ordnance
        ("PlanetaryArtilleryGun", "Artillery Gun",          "Armor",   "Military",   880f,     0f,     0f, new(0.85f, 0.90f, 6.40f), new(0.28f, 0.26f, 0.22f, 1f), false, null),
        ("TankTurretTop",         "Tank Turret",            "Armor",   "Military",   650f,     0f,     0f, new(2.10f, 0.88f, 2.60f), new(0.24f, 0.27f, 0.19f, 1f), false, null),
        ("TankCannonBarrel",      "Tank Barrel",            "Armor",   "Military",   320f,     0f,     0f, new(0.24f, 0.24f, 3.20f), new(0.20f, 0.22f, 0.24f, 1f), false, null),
        ("CarBodyFender",         "Car Fender",             "Armor",   "Civil",       55f,     0f,     0f, new(0.45f, 0.55f, 1.65f), new(0.42f, 0.26f, 0.20f, 1f), false, null),
        ("CarRollCage",           "Roll-Cage Arch",         "Armor",   "Civil",       75f,     0f,     0f, new(1.25f, 0.95f, 1.40f), new(0.22f, 0.24f, 0.26f, 1f), false, null),

        // Vehicle Chassis & Drivetrain
        ("FrameTubes",            "Tube Frame Kit",         "Chassis", "Civil",       85f,     0f,     0f, new(1.00f, 1.00f, 1.00f), new(0.35f, 0.37f, 0.40f, 1f), true,  null),
        ("AxleShaft",             "Drive Axle",             "Chassis", "Civil",       65f,     0f,     0f, new(1.40f, 0.25f, 0.25f), new(0.30f, 0.32f, 0.35f, 1f), false, null),
        ("SuspensionKit",         "Suspension Strut",       "Chassis", "Civil",       45f,     0f,     0f, new(0.35f, 0.70f, 0.35f), new(0.65f, 0.48f, 0.14f, 1f), false, null),
        ("CarWheel",              "Offroad Wheel",          "Chassis", "Civil",       55f,     0f,     0f, new(0.36f, 0.80f, 0.80f), new(0.14f, 0.15f, 0.16f, 1f), false, null),
        ("TreadUnit",             "Heavy Track Unit",       "Chassis", "Military",   280f,   800f,     0f, new(0.65f, 0.70f, 2.40f), new(0.30f, 0.31f, 0.33f, 1f), false, null),
        ("MechLegKit",            "Mech Leg Assy",          "Chassis", "Industrial", 340f,   650f,     0f, new(0.55f, 1.80f, 0.65f), new(0.55f, 0.44f, 0.16f, 1f), false, null),

        // Station Consoles, Hatches, Machines & Furniture
        ("MachineConsole",        "Logic Console",          "Station", "Industrial", 120f,     0f,     0f, new(0.95f, 1.30f, 0.75f), new(0.24f, 0.34f, 0.44f, 1f), false, null),
        ("ShipAirlockHatch",      "Airlock Hatch",          "Station", "Industrial", 190f,     0f,     0f, new(1.15f, 1.95f, 0.20f), new(0.35f, 0.38f, 0.42f, 1f), true,  null),
        ("DoorControlConsole",    "Door Console",           "Station", "Industrial",  80f,     0f,     0f, new(0.80f, 1.15f, 0.65f), new(0.28f, 0.34f, 0.40f, 1f), false, null),
        ("CommConsole",           "Comms Console",          "Station", "Industrial",  95f,     0f,     0f, new(0.95f, 1.25f, 0.70f), new(0.24f, 0.36f, 0.46f, 1f), false, null),
        ("GravityConsole",        "Gravity Console",        "Station", "Industrial", 140f,     0f,     0f, new(1.00f, 1.30f, 0.80f), new(0.30f, 0.28f, 0.46f, 1f), false, null),
        ("PowerConsole",          "Power Console",          "Station", "Industrial", 110f,     0f,     0f, new(0.95f, 1.25f, 0.70f), new(0.42f, 0.36f, 0.20f, 1f), false, null),
        ("BatteryBank",           "Battery Bank",           "Station", "Industrial", 260f,     0f,     0f, new(1.00f, 1.20f, 0.85f), new(0.26f, 0.42f, 0.32f, 1f), true,  null),
        ("ChipPrinter",           "Chip Printer",           "Station", "Industrial", 120f,     0f,     0f, new(0.90f, 1.10f, 0.80f), new(0.36f, 0.38f, 0.42f, 1f), false, null),
        ("VendingMachine",        "Vending Machine",        "Station", "Civil",      180f,     0f,     0f, new(1.00f, 1.95f, 0.85f), new(0.50f, 0.22f, 0.22f, 1f), false, null),
        ("FactoryTerminal",       "Factory Terminal",       "Station", "Industrial", 110f,     0f,     0f, new(0.90f, 1.35f, 0.75f), new(0.22f, 0.38f, 0.50f, 1f), false, null),
        ("WorkbenchStation",      "Workbench",              "Station", "Civil",      140f,     0f,     0f, new(1.50f, 0.95f, 0.85f), new(0.44f, 0.34f, 0.24f, 1f), false, null),
        ("Chair",                 "Crew Chair",             "Station", "Civil",       22f,     0f,     0f, new(0.55f, 0.90f, 0.55f), new(0.34f, 0.36f, 0.38f, 1f), false, null),
        ("Light",                 "Station Light",          "Station", "Civil",        8f,     0f,     0f, new(0.40f, 0.16f, 0.40f), new(0.95f, 0.92f, 0.75f, 1f), false, null),

        // Wiring / Board Components
        ("CircuitBoard",          "Circuit Board",          "Utility", "Industrial",   2f,     0f,     0f, new(0.28f, 0.04f, 0.20f), new(0.14f, 0.42f, 0.22f, 1f), false, null),
        ("WireSpool",             "Wire Spool",             "Utility", "Industrial",   2f,     0f,     0f, new(0.18f, 0.18f, 0.18f), new(0.75f, 0.42f, 0.18f, 1f), false, null),
        ("BoardSource",           "Board Power Src",        "Utility", "Industrial",   1f,     0f,     0f, new(0.12f, 0.08f, 0.12f), new(0.85f, 0.70f, 0.18f, 1f), false, null),
        ("BoardActuator",         "Board Actuator",         "Utility", "Industrial",   1f,     0f,     0f, new(0.12f, 0.08f, 0.12f), new(0.85f, 0.25f, 0.25f, 1f), false, null),

        // Structural Map Brush
        ("MapBrush",              "Structural Slab",        "Grid",    "Civil", 120f,     0f,     0f, new(2.00f, 0.25f, 2.00f), new(0.42f, 0.45f, 0.48f, 1f), true,  null),

        // Utility & Fuel
        ("FuelTankUnit",          "Fuel Tank Unit",         "Utility", "Civil", 160f,     0f,     0f, new(0.75f, 0.65f, 1.15f), new(0.55f, 0.14f, 0.12f, 1f), false, null),
        ("JerryCan",              "Fuel Canister",          "Utility", "Civil",  22f,     0f,     0f, new(0.32f, 0.45f, 0.20f), new(0.65f, 0.16f, 0.12f, 1f), false, null),
        ("SteeringWheelDoodad",   "Steering Wheel",         "Utility", "Civil",   6f,     0f,     0f, new(0.38f, 0.38f, 0.18f), new(0.18f, 0.18f, 0.20f, 1f), false, null),
        ("GasPedalDoodad",        "Throttle Pedal",         "Utility", "Civil",   3f,     0f,     0f, new(0.15f, 0.25f, 0.15f), new(0.28f, 0.28f, 0.30f, 1f), false, null),
        ("BrakePedalDoodad",      "Brake Pedal",            "Utility", "Civil",   3f,     0f,     0f, new(0.18f, 0.22f, 0.15f), new(0.32f, 0.24f, 0.24f, 1f), false, null),
        ("FuelGaugeDoodad",       "Fuel Gauge",             "Utility", "Civil",   2f,     0f,     0f, new(0.16f, 0.16f, 0.10f), new(0.22f, 0.26f, 0.30f, 1f), false, null),
    ];

    private static readonly float[] GridStepOptions = [1.0f, 0.5f, 0.25f, 0.125f, 0f];
    private static readonly float[] AngleSnapOptions = [15f, 90f, 0f];

    private static readonly Vector4 GridColor = new(0.85f, 0.90f, 1.0f, 0.18f);
    private static readonly Vector4 AxisXColor = new(1.0f, 0.35f, 0.35f, 0.6f);
    private static readonly Vector4 AxisZColor = new(0.35f, 0.65f, 1.0f, 0.6f);
    private static readonly Vector4 ComColor = new(1.0f, 0.85f, 0.15f, 1.0f);
    private static readonly Vector4 ColColor = new(0.20f, 0.90f, 1.0f, 1.0f);
    private static readonly Vector4 CotColor = new(1.0f, 0.30f, 0.85f, 1.0f);
    private static readonly Vector4 SelectColor = new(1.0f, 1.0f, 1.0f, 1.0f);
    private static readonly Vector4 NodeIdleColor = new(0.20f, 0.92f, 0.42f, 0.88f);
    private static readonly Vector4 NodeSnapColor = new(0.25f, 1.0f, 0.95f, 1.0f);
    private static readonly Vector4 GhostHitColor = new(0.25f, 1.0f, 0.55f, 0.95f);
    private static readonly Vector4 GhostFreeColor = new(1.0f, 0.78f, 0.20f, 0.90f);

    private sealed record DesignEntry(string Name, string KindTag, string Source, bool IsMap);

    private EditorViewport _view = null!;
    private Entity _root = Entity.Null, _overlay = Entity.Null, _categoryRail = Entity.Null, _partPalette = Entity.Null;
    private Entity _statusLabel, _designLabel, _loadDesignBtn, _aghostBtn, _symLabel, _axisLabel, _nodeSnapLabel, _gridLabel, _snapLabel, _toolLabel, _statsLabel, _overlaysLabel, _bucketTitleLabel;
    private Entity _craftNameInput, _scaleInput, _gridInput, _angleInput, _mirrorBtn, _hoverTooltip, _tooltipTitle, _tooltipSub;
    private Entity _hullSculptBtn, _hullSubdivBtn, _hullMatBtn, _hullSectorBtn;
    private HullMaterialKind _paintMaterial = HullMaterialKind.RolledHomogeneousArmor;
    private bool _hullSculptMode;
    private int _sculptVertexIdx = -1;
    private int _sculptFaceIdx = -1;
    private int _nextPartId = 1;
    private int _ghostParentPartId = -1;
    private readonly List<HeldChildSubpart> _heldChildren = new();
    private Entity _aghost = Entity.Null;
    private bool _aghostMode;
    private readonly List<DesignEntry> _designs = new();
    private int _designIndex;
    private readonly Entity[] _paletteSlots = new Entity[16];
    private readonly List<CatalogPart> _catalog = new();
    private readonly Dictionary<string, int> _catalogById = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, uint> _proceduralMeshCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<int> _filteredIndices = new(64);
    private string _activeTypeFilter = "All";
    private string _activeFactionFilter = "All";
    private int _pageIndex;
    private readonly Queue<string> _pending = new();

    private readonly List<PlacedPart> _parts = new();
    private readonly List<Entity> _ghostEntities = new();
    private readonly List<FactorySnapMath.SymmetryPlacement> _ghostTransforms = new(8);
    private Entity _hullMetaballEntity = Entity.Null;
    private int _catalogIndex;
    private int _selectedPart = -1;
    private int _nextSymmetryGroupId = 1;
    private SymmetryMode _symmetry = SymmetryMode.Mirror2;
    private bool _radialAxisY; // false = Z-axis (aircraft/ship), true = Y-axis (vertical tower/station)
    private bool _nodeSnapEnabled = true;
    private int _gridStepIndex = 1; // default 0.50m
    private int _angleSnapIndex;    // default 15 deg
    private float _customGridStep = 0.50f;
    private float _customAngleSnapDeg = 15f;
    private float _buildPlaneY = 0.5f;
    private bool _gizmoMode;
    private bool _placing;
    private bool _pickedUpExisting;
    private bool _mirrorHeldX;
    private bool _ghostNodeSnapped;
    private bool _ghostSurfaceHit;
    private Vector3 _ghostHitPoint;
    private Vector3 _ghostHitNormal = Vector3.UnitY;
    private Quaternion _ghostRotOffset = Quaternion.Identity;
    private Vector3 _ghostScaleOffset = Vector3.One;
    private bool _showVectors = true;
    private ShellSpineStyle _hullBlendStyle = ShellSpineStyle.None;
    private string _designName = "CustomCraft";
    private string _statusText = "Hover any part thumbnail for name & specs. Press M to mirror, type a Craft Name to save a new craft.";
    private bool _uiDirty = true;
    private bool _hullMetaballDirty;

    public TransformGizmo Gizmo { get; } = new() { ShowScale = true, Local = true, MoveSnap = 0.5f, RotateSnapDegrees = 15f };

    public override void RegisterSystem()
    {
        _view = new EditorViewport(this, Proto, new Vector3D<double>(0, 0, 0), "EditorOverlayDot") { MaxDistance = 160f };
    }

    [Event]
    public void OnTerminalAltClick(Entity<FactoryTerminalComponent> terminal, ref AltClickEvent ev)
    {
        if (ev.Handled) return;
        ev.Handled = true;
        if (!ev.Click)
        {
            ev.Result = $"Alt-click: Open {terminal.Comp.Label ?? "Factory Floor"}";
            return;
        }
        _screens.Show(ScreenId);
        ev.Result = "Opened Factory Floor.";
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (_screens.CurrentScreen != ScreenId) return;
        if (!ev.Widget.IsAlive() || !ev.Widget.Has<WidgetClickActionComponent>()) return;
        string? action = ev.Widget.Get<WidgetClickActionComponent>().Action;
        if (string.IsNullOrEmpty(action) || !action.StartsWith("factory:", StringComparison.Ordinal)) return;
        _pending.Enqueue(action);
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (_screens.CurrentScreen != ScreenId) return;
        string val = (ev.Text ?? string.Empty).Trim();
        switch (ev.Action)
        {
            case "factory:set-name":
            {
                string clean = SanitizeCraftName(val);
                if (clean.Length > 0)
                {
                    _designName = clean;
                    SetText(_craftNameInput, _designName);
                    SetStatus($"Craft name set to '{_designName}'. Click Save Craft Map or Save Prototype to save under this name.");
                }
                break;
            }
            case "factory:set-scale":
                if (TryParseScale(val, out Vector3 scl))
                {
                    scl = Vector3.Clamp(scl, new Vector3(0.15f), new Vector3(8.0f));
                    _ghostScaleOffset = scl;
                    if (!_placing && _selectedPart >= 0 && _selectedPart < _parts.Count)
                    {
                        var part = _parts[_selectedPart];
                        var pSpec = _catalog[part.CatalogIndex];
                        part.UserScale = scl;
                        part.Scale = ComputeEntityScale(pSpec, part.UserScale, part.MirroredX);
                        SyncPartTransform(part);
                        SyncSymmetryGroup(part);
                        _hullMetaballDirty = true;
                        SetStatus($"Scaled {pSpec.Label} -> {FormatScale(scl)} (snap nodes rescaled accurately).");
                    }
                    else
                    {
                        SetStatus($"Placement scale -> {FormatScale(scl)} (snap nodes rescaled accurately).");
                    }
                    _uiDirty = true;
                }
                break;
            case "factory:set-grid":
                if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float g) && g >= 0f && g <= 10f)
                {
                    _customGridStep = g;
                    Gizmo.MoveSnap = g;
                    SetStatus(g > 0f ? $"Grid step set to {g:0.###} m." : "Grid step set to FREE.");
                    _uiDirty = true;
                }
                break;
            case "factory:set-angle":
                if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float ang) && ang >= 0f && ang <= 180f)
                {
                    _customAngleSnapDeg = ang;
                    Gizmo.RotateSnapDegrees = ang > 0f ? ang : 5f;
                    SetStatus(ang > 0f ? $"Angle snap set to {ang:0.#}°." : "Angle snap set to FREE (5°).");
                    _uiDirty = true;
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

        if (_aghostMode)
        {
            if (!_aghost.IsAlive()) ExitAghostMode();
            else
            {
                if (!Input.IsKeyboardCapturedByUi && !_spawnMenu.IsOpen && !_spawnMenu.Took)
                {
                    if (Input.IsKeyPressedRaw(Key.T)) ExitAghostMode();
                    else if (Input.IsKeyPressedRaw(Key.Escape) && !_spawnMenu.Placing && !IsAghostBagOpen()) ExitAghostMode();
                }
            }
            if (_hullMetaballDirty) RebuildHullMetaballMesh();
            if (_uiDirty) RefreshUi();
            return;
        }

        _view.UpdateCamera(blockMouse: Gizmo.Dragging || _spawnMenu.IsOpen || _spawnMenu.Placing);
        if (!_spawnMenu.IsOpen && !_spawnMenu.Placing && !_spawnMenu.Took) HandleInput();
        if (_placing) UpdatePlacementGhosts();
        if (_hullMetaballDirty) RebuildHullMetaballMesh();
        DrawOverlay();
        UpdateHoverTooltip();
        if (_uiDirty) RefreshUi();
    }

    private void Attach(Entity root)
    {
        _root = root;
        _overlay = Proto.FindWidget(root, "Overlay");
        _categoryRail = Proto.FindWidget(root, "CategoryRail");
        _partPalette = Proto.FindWidget(root, "PartPalette");
        _statusLabel = Proto.FindWidget(root, "StatusLabel");
        _designLabel = Proto.FindWidget(root, "DesignLabel");
        _loadDesignBtn = Proto.FindWidget(root, "LoadDesignButton");
        _aghostBtn = Proto.FindWidget(root, "AghostButton");
        _symLabel = Proto.FindWidget(root, "SymmetryButton");
        _axisLabel = Proto.FindWidget(root, "AxisButton");
        _nodeSnapLabel = Proto.FindWidget(root, "NodeSnapButton");
        _gridLabel = Proto.FindWidget(root, "GridButton");
        _snapLabel = Proto.FindWidget(root, "SnapButton");
        _toolLabel = Proto.FindWidget(root, "ToolButton");
        _statsLabel = Proto.FindWidget(root, "StatsLabel");
        _overlaysLabel = Proto.FindWidget(root, "OverlaysButton");
        _bucketTitleLabel = Proto.FindWidget(root, "BucketTitleLabel");
        _craftNameInput = Proto.FindWidget(root, "CraftNameInput");
        _scaleInput = Proto.FindWidget(root, "ScaleInput");
        _gridInput = Proto.FindWidget(root, "GridInput");
        _angleInput = Proto.FindWidget(root, "AngleInput");
        _mirrorBtn = Proto.FindWidget(root, "MirrorButton");
        _hoverTooltip = Proto.FindWidget(root, "HoverTooltip");
        _tooltipTitle = Proto.FindWidget(root, "TooltipTitle");
        _tooltipSub = Proto.FindWidget(root, "TooltipSub");
        _hullSculptBtn = Proto.FindWidget(root, "HullSculptButton");
        _hullSubdivBtn = Proto.FindWidget(root, "HullSubdivButton");
        _hullMatBtn = Proto.FindWidget(root, "HullPaintMatButton");
        _hullSectorBtn = Proto.FindWidget(root, "HullSectorButton");
        for (int i = 0; i < _paletteSlots.Length; i++)
            _paletteSlots[i] = Proto.FindWidget(root, $"PaletteSlot{i}");
        SetText(_craftNameInput, _designName);

        _craftInterior.SuppressRuntimeHatches = true;
        _hullSculptMode = false;
        _sculptVertexIdx = -1;
        _sculptFaceIdx = -1;

        BuildCatalog();
        BuildDesignBrowser();
        _pageIndex = 0;
        RebuildBucketSlots();

        _singlePlayer.Leave();
        _view.PlaceStage(Vector3D<double>.Zero);
        _view.EnsureCamera();
        _view.Distance = 10.5f;
        _view.Pitch = 0.42f;
        _view.Yaw = 0.65f;
        _view.FocusOffset = new Vector3(0f, 1.2f, 0f);
        _spawnMenu.Enter(ScreenId, this);

        ClearStage();
        SetStatus($"Loaded {_catalog.Count} parts. Press T for Aghost wire/edit mode, F7 for Spawn Menu, or Save Craft Map -> Assets/Crafts.");
        _uiDirty = true;
    }

    private void Detach()
    {
        _craftInterior.SuppressRuntimeHatches = false;
        _hullSculptMode = false;
        _sculptVertexIdx = -1;
        _sculptFaceIdx = -1;
        if (_aghostMode) ExitAghostMode();
        _spawnMenu.Leave();
        CancelPlacement();
        ClearStage();
        _view.Close();
        _root = _overlay = _categoryRail = _partPalette = _statusLabel = _designLabel = _loadDesignBtn = _aghostBtn = _symLabel = _axisLabel = _nodeSnapLabel = _gridLabel = _snapLabel = _toolLabel = _statsLabel = _overlaysLabel = _bucketTitleLabel = _craftNameInput = _scaleInput = _gridInput = _angleInput = _mirrorBtn = _hoverTooltip = _tooltipTitle = _tooltipSub = _hullSculptBtn = _hullSubdivBtn = _hullMatBtn = _hullSectorBtn = Entity.Null;
        Array.Clear(_paletteSlots);
    }

    // -------------------------------------------------------------------------
    // Aghost Manipulation Mode (T) & F7 Spawn Menu (ISpawnTarget)
    // -------------------------------------------------------------------------

    private bool IsAghostBagOpen() =>
        _aghost.IsAlive() && _aghost.Has<AdminGhostComponent>() &&
        _aghost.Get<AdminGhostComponent>().Bag is var bag && bag.IsAlive() &&
        bag.Has<InventoryGridComponent>() && bag.Get<InventoryGridComponent>().IsOpen;

    private void ToggleAghostMode()
    {
        if (_aghostMode) ExitAghostMode();
        else EnterAghostMode();
    }

    private void EnterAghostMode()
    {
        if (_aghostMode) return;
        CancelPlacement();
        Vector3D<double> camPos = _view.Camera.IsAlive() && _view.Camera.Has<TransformComponent>()
            ? _view.Camera.Get<TransformComponent>().Position
            : _view.Origin + new Vector3D<double>(0, 2.2, 5.0);
        Quaternion camRot = _view.Camera.IsAlive() && _view.Camera.Has<TransformComponent>()
            ? _view.Camera.Get<TransformComponent>().Rotation
            : Quaternion.Identity;
        if (_view.Camera.IsAlive() && _view.Camera.Has<CameraComponent>())
            _view.Camera.Get<CameraComponent>().IsActive = false;

        _aghost = _ghosts.EnterEditorFlyGhost(camPos, camRot, stockWiringKit: true);
        if (!_aghost.IsAlive())
        {
            if (_view.Camera.IsAlive() && _view.Camera.Has<CameraComponent>())
                _view.Camera.Get<CameraComponent>().IsActive = true;
            SetStatus("Failed to spawn AdminGhost in Factory Floor.");
            return;
        }
        _aghostMode = true;
        if (_root.IsAlive() && _root.Has<UiScreenComponent>()) _root.Get<UiScreenComponent>().Modal = false;
        SetPaletteVisible(false);
        SetStatus("AGHOST MODE: WASD+Space/Ctrl fly, B bag (wiring kit loaded), Alt+click boards/items, F7 spawn, T exit Aghost.");
    }

    private void ExitAghostMode()
    {
        if (!_aghostMode) return;
        _aghostMode = false;
        if (_root.IsAlive() && _root.Has<UiScreenComponent>()) _root.Get<UiScreenComponent>().Modal = true;
        SyncLivePartsFromStage();
        _ghosts.LeaveEditorFlyGhost();
        _aghost = Entity.Null;
        if (_view.Camera.IsAlive() && _view.Camera.Has<CameraComponent>())
            _view.Camera.Get<CameraComponent>().IsActive = true;
        SetPaletteVisible(true);
        Input.SetCursorMode(EngineCursorMode.Normal);
        SetStatus($"Exited Aghost mode ({_parts.Count} parts tracked). Save Craft Map to keep all wiring & board edits.");
    }

    private void SetPaletteVisible(bool visible)
    {
        if (_categoryRail.IsAlive() && _categoryRail.Has<WidgetComponent>()) _categoryRail.Get<WidgetComponent>().Visible = visible;
        if (_partPalette.IsAlive() && _partPalette.Has<WidgetComponent>()) _partPalette.Get<WidgetComponent>().Visible = visible;
    }

    private void SyncLivePartsFromStage()
    {
        var tracked = new HashSet<Entity>();
        for (int i = _parts.Count - 1; i >= 0; i--)
        {
            var p = _parts[i];
            if (!p.Live.IsAlive())
            {
                _parts.RemoveAt(i);
                continue;
            }
            tracked.Add(p.Live);
            if (p.Live.Has<TransformComponent>())
            {
                var t = p.Live.Get<TransformComponent>();
                p.Position = (t.Position - _view.Origin).ToFloat();
                p.Rotation = Quaternion.Normalize(t.Rotation);
                p.Scale = t.Scale;
                if (p.CatalogIndex >= 0 && p.CatalogIndex < _catalog.Count)
                {
                    Vector3 baseS = Vector3.Max(Vector3.Abs(_catalog[p.CatalogIndex].BaseProtoScale), new Vector3(0.01f));
                    p.UserScale = Vector3.Max(Vector3.Abs(t.Scale) / baseS, new Vector3(0.05f));
                }
            }
        }

        // Absorb any loose entities dropped by Aghost or spawned onto the Factory Floor stage
        var looseQ = new QueryDescription().WithAll<TransformComponent, SpawnedFromComponent>()
            .WithNone<WidgetRectComponent, ParentComponent, GhostComponent, AdminGhostComponent, StoredMeshComponent>();
        var discovered = new List<(Entity Ent, string ProtoId, Vector3 Pos, Quaternion Rot, Vector3 Scale)>();
        Core.World.Query(in looseQ, (Entity e, ref TransformComponent t, ref SpawnedFromComponent sf) =>
        {
            if (tracked.Contains(e) || e == _view.Camera || e == _view.Sun || e == _hullMetaballEntity || e == _aghost) return;
            if (e.Has<NotPossessableComponent>()) return;
            if ((t.Position - _view.Origin).LengthSquared > 60.0 * 60.0) return;
            if (string.IsNullOrWhiteSpace(sf.Prototype)) return;
            discovered.Add((e, sf.Prototype, (t.Position - _view.Origin).ToFloat(), Quaternion.Normalize(t.Rotation), t.Scale));
        });

        foreach (var d in discovered)
        {
            int cIdx = EnsureCatalogEntryForEntity(d.ProtoId);
            var spec = _catalog[cIdx];
            Vector3 baseS = Vector3.Max(Vector3.Abs(spec.BaseProtoScale), new Vector3(0.01f));
            Vector3 uScale = Vector3.Max(Vector3.Abs(d.Scale) / baseS, new Vector3(0.05f));
            _parts.Add(new PlacedPart
            {
                ProtoId = spec.Id,
                CatalogIndex = cIdx,
                Kind = PartKind.Entity,
                IsGridPiece = spec.IsGridPiece,
                Position = d.Pos,
                Rotation = d.Rot,
                Scale = d.Scale,
                UserScale = uScale,
                MirroredX = d.Scale.X < 0f,
                BaseVisualSize = spec.VisualSize,
                Live = d.Ent,
                SymmetryGroupId = _nextSymmetryGroupId++,
                Symmetry = SymmetryMode.Single,
                SymmetrySlot = 0,
                MassKg = spec.Mass,
                ThrustN = spec.Thrust,
                LiftN = spec.Lift
            });
        }
    }

    // ISpawnTarget implementation so F7 Spawn Menu spawns directly into Factory Floor!
    public double Floor => _buildPlaneY;

    public bool Put(string prototype, in SpawnSpot spot, out string said)
    {
        if (string.IsNullOrWhiteSpace(prototype) || !Proto.HasEntityPrototype(prototype))
        {
            said = $"Unknown prototype '{prototype}'.";
            return false;
        }
        int cIdx = EnsureCatalogEntryForEntity(prototype);
        Vector3 localPos = (spot.At - _view.Origin).ToFloat();
        int idx = SpawnPart(cIdx, localPos, Quaternion.Normalize(spot.Turn), _nextSymmetryGroupId++, SymmetryMode.Single, 0);
        if (idx < 0) { said = $"Could not spawn '{prototype}'."; return false; }
        _selectedPart = idx;
        _hullMetaballDirty = true;
        _uiDirty = true;
        said = $"Spawned '{prototype}' into Factory Floor.";
        SetStatus(said);
        return true;
    }

    public bool Put(SpawnPartPrototype part, in SpawnSpot spot, out string said) =>
        Put(part.Entity, spot.For(part, MapMath.Euler(part.Turn)), out said);

    public bool Stamp(in LevelStampComponent what, in TransformComponent at, Entity replaced, out string said)
    {
        // Flattening a craft/level into Factory Floor keeps every craft leaf-only with ZERO map dependency chains!
        string? path = MapFiles.Resolve(what.Level);
        if (path == null) { said = $"Craft or level '{what.Level}' not found."; return false; }
        Vector3 offset = (at.Position - _view.Origin).ToFloat();
        int before = _parts.Count;
        LoadMapDesign(path, offset, Quaternion.Normalize(at.Rotation));
        int added = _parts.Count - before;
        _hullMetaballDirty = true;
        _uiDirty = true;
        said = $"Imported '{what.Level}' ({added} flattened parts — no map dependency chain).";
        SetStatus(said);
        return added > 0;
    }

    public bool Remove(Entity stamp, out string said) { said = "Delete parts directly in Factory Floor."; return false; }
    public bool Go(Entity stamp, out string said) { said = "Fly with Aghost mode (T) in Factory Floor."; return false; }

    // -------------------------------------------------------------------------
    // Unified Catalog Builder: All Vehicle, Grid, Ring, Station & Pipe Parts
    // -------------------------------------------------------------------------

    private void BuildCatalog()
    {
        _catalog.Clear();
        _catalogById.Clear();

        void Add(CatalogPart part)
        {
            if (_catalogById.ContainsKey(part.Id)) return;
            if (part.Kind == PartKind.Entity)
                ResolveEntityGeometry(part);
            if (part.Nodes.Count == 0)
                part.Nodes = FactorySnapMath.GenerateDefaultNodes(part.LocalCenter, part.VisualSize, isPipe: part.Bucket == "Pipes", isWing: part.Bucket == "Wings");
            _catalogById[part.Id] = _catalog.Count;
            _catalog.Add(part);
        }

        // 1. Curated vehicle, aircraft, tank, mech, station & utility entity prototypes
        foreach (var c in CuratedEntities)
        {
            if (!Proto.HasEntityPrototype(c.Id)) continue;
            Add(new CatalogPart
            {
                Id = c.Id,
                Label = c.Label,
                Bucket = c.Bucket,
                Faction = c.Faction,
                Kind = PartKind.Entity,
                IsGridPiece = c.IsGrid,
                Mass = c.Mass,
                Thrust = c.Thrust,
                Lift = c.Lift,
                VisualSize = c.Size,
                Color = c.Color,
                MirrorPairId = c.MirrorPair
            });
        }

        // 2. Optional SDF Hull Metaball Node in Utility
        Add(new CatalogPart
        {
            Id = "HullMetaballNode",
            Label = "Hull Metaball",
            Bucket = "Utility",
            Faction = "Civil",
            Kind = PartKind.Metaball,
            IsGridPiece = false,
            Mass = 40f,
            VisualSize = new Vector3(0.90f, 0.90f, 0.90f),
            Color = new Vector4(0.30f, 0.85f, 0.55f, 1f)
        });

        // 3. Auto-discover ALL remaining buildable vehicle, machine, console, doodad, board, chip, material & tool entity prototypes
        // so NO part in the engine is ever missing from Factory Floor!
        foreach (string id in Proto.EntityPrototypeIds.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
        {
            if (_catalogById.ContainsKey(id) || ShouldExcludeEntityFromCatalog(id)) continue;
            var (bucket, faction, size, color, mass, isGrid) = ClassifyEntityPrototype(id);
            Add(new CatalogPart
            {
                Id = id,
                Label = FormatPartLabel(id),
                Bucket = bucket,
                Faction = faction,
                Kind = PartKind.Entity,
                IsGridPiece = isGrid,
                Mass = mass,
                VisualSize = size,
                Color = color
            });
        }
    }

    /// <summary>
    /// Reads the entity prototype's actual Transform.Scale and 3D mesh bounds (if LoadMesh is present) so snap nodes
    /// and user scaling never mismatch the rendered model or wipe out prototype scale!
    /// </summary>
    private void ResolveEntityGeometry(CatalogPart part)
    {
        if (Proto.TryGetEntityPrototype(part.Id) is not { } bp)
        {
            part.BaseProtoScale = part.VisualSize;
            part.LocalCenter = Vector3.Zero;
            return;
        }
        Vector3 protoScale = Vector3.One;
        if (bp.Components.TryGetValue("Transform", out var tfFields) &&
            Proto.TryCreateComponent("Transform", tfFields, bp.ID, out var tfObj) &&
            tfObj is TransformComponent tc && tc.Scale != default)
        {
            protoScale = tc.Scale;
        }
        string? meshPath = null;
        Vector3 meshOffset = Vector3.Zero;
        if (bp.Components.TryGetValue("LoadMesh", out var meshFields) &&
            Proto.TryCreateComponent("LoadMesh", meshFields, bp.ID, out var meshObj) &&
            meshObj is LoadMeshComponent lm && !string.IsNullOrWhiteSpace(lm.MeshPath))
        {
            meshPath = lm.MeshPath;
            meshOffset = lm.Offset;
        }

        // Procedural craft components (HullCage, FrameGraph, TrackAssembly, WheelAssembly, WingAssembly, ContinuousPipeGraph)
        // ALREADY generate their mesh in true 1:1 world metres via CraftMeshSystem -> BaseProtoScale MUST stay protoScale (1,1,1)!
        if (TryResolveProceduralCraftBounds(bp, protoScale, out Vector3 procCenter, out Vector3 procSize))
        {
            part.HasMeshModel = true;
            part.BaseProtoScale = protoScale;
            part.LocalCenter = procCenter;
            part.VisualSize = Vector3.Max(procSize, new Vector3(0.08f));
            return;
        }

        if (meshPath != null)
        {
            part.HasMeshModel = true;
            part.BaseProtoScale = protoScale;
            if (_icons.TryGetMeshBounds(meshPath, out var mCenter, out var mSize))
            {
                part.LocalCenter = (mCenter + meshOffset) * protoScale;
                part.VisualSize = Vector3.Max(mSize * Vector3.Abs(protoScale), new Vector3(0.08f));
            }
            else
            {
                part.LocalCenter = meshOffset * protoScale;
                part.VisualSize = Vector3.Max(part.VisualSize * Vector3.Abs(protoScale), new Vector3(0.08f));
            }
        }
        else
        {
            // No LoadMesh and no procedural craft mesh: FactoryFloor renders a 1x1x1 unit cube scaled by VisualSize!
            part.HasMeshModel = false;
            part.BaseProtoScale = Vector3.Max(part.VisualSize, new Vector3(0.08f));
            part.LocalCenter = Vector3.Zero;
        }
    }

    private bool TryResolveProceduralCraftBounds(Asswipe.Shared.Prototypes.EntityPrototype bp, Vector3 protoScale, out Vector3 localCenter, out Vector3 visualSize)
    {
        localCenter = Vector3.Zero;
        visualSize = Vector3.One;
        Vector3 absScale = Vector3.Abs(protoScale);

        if (bp.Components.TryGetValue("HullCage", out var hcFields) &&
            Proto.TryCreateComponent("HullCage", hcFields, bp.ID, out var hcObj) &&
            hcObj is HullCageComponent hc)
        {
            var cage = CraftDesign.ResolveHull(ref hc);
            if (cage != null && cage.Vertices.Count > 0)
            {
                cage.ComputeMassProperties(out _, out _, out Vector3 bMin, out Vector3 bMax);
                localCenter = (bMin + bMax) * 0.5f * protoScale;
                visualSize = (bMax - bMin) * absScale;
                return true;
            }
        }
        if (bp.Components.TryGetValue("FrameGraph", out var fgFields) &&
            Proto.TryCreateComponent("FrameGraph", fgFields, bp.ID, out var fgObj) &&
            fgObj is FrameGraphComponent fg)
        {
            var graph = CraftDesign.ResolveFrame(ref fg);
            if (graph != null && graph.Nodes.Count > 0)
            {
                Vector3 bMin = new(float.MaxValue), bMax = new(float.MinValue);
                foreach (var n in graph.Nodes) { bMin = Vector3.Min(bMin, n.Position); bMax = Vector3.Max(bMax, n.Position); }
                bMin -= new Vector3(0.08f); bMax += new Vector3(0.08f);
                localCenter = (bMin + bMax) * 0.5f * protoScale;
                visualSize = (bMax - bMin) * absScale;
                return true;
            }
        }
        if (bp.Components.TryGetValue("TrackAssembly", out var trFields) &&
            Proto.TryCreateComponent("TrackAssembly", trFields, bp.ID, out var trObj) &&
            trObj is TrackAssemblyComponent tr)
        {
            visualSize = new Vector3(tr.TrackWidth, tr.RoadWheelRadius * 2.2f, tr.Length) * absScale;
            localCenter = Vector3.Zero;
            return true;
        }
        if (bp.Components.TryGetValue("WheelAssembly", out var whFields) &&
            Proto.TryCreateComponent("WheelAssembly", whFields, bp.ID, out var whObj) &&
            whObj is WheelAssemblyComponent wh)
        {
            visualSize = new Vector3(wh.Width, wh.Radius * 2f, wh.Radius * 2f) * absScale;
            localCenter = Vector3.Zero;
            return true;
        }
        if (bp.Components.TryGetValue("WingAssembly", out var wgFields) &&
            Proto.TryCreateComponent("WingAssembly", wgFields, bp.ID, out var wgObj) &&
            wgObj is WingAssemblyComponent wg)
        {
            visualSize = new Vector3(wg.Span, MathF.Max(0.14f, wg.RootChord * wg.ThicknessRatio), wg.RootChord) * absScale;
            localCenter = new Vector3(wg.Span * 0.5f, 0f, 0f) * protoScale;
            return true;
        }
        if (bp.Components.ContainsKey("ContinuousPipeGraph"))
        {
            visualSize = new Vector3(0.24f, 0.24f, 1.0f) * absScale;
            localCenter = Vector3.Zero;
            return true;
        }
        return false;
    }

    private bool ShouldExcludeEntityFromCatalog(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || char.IsLower(id[0])) return true;
        if (id is "AdminGhost" or "AdminGhostGlove" or "AdminGhostBag" or "Ghost" or "PossessCamera" or "GhostBody"
            or "Camera" or "EditorCamera" or "CombatCamera" or "LightSun" or "LightProbe"
            or "PlayerCharacter" or "PlayerEntity" or "HumanBody"
            or "ArmoredFoe" or "BigBug" or "SwordDummy"
            or "Planet" or "HomePlanet" or "NearMoonGround" or "FarMoonGround" or "Moon"
            or "MapSettings" or "MapLane" or "MapZone" or "PlayerSpawn" or "EnemySpawn" or "ItemSpawn"
            or "BlockStation" or "BuiltGrid" or "MapSpace" or "LevelStamp"
            or "VendingBody" or "VendingLedge" or "VendedCanteen" or "VendedKnife"
            or "Canteen" or "Mop" or "Broom" or "Shovel" or "Bucket"
            or "BandageRoll" or "SwabPack" or "Scalpel" or "BoneSaw" or "NeedleAndThread" or "Crutch"
            or "ConsoleKeyCard" or "MachinePlaceholderBox" or "ScreenPane" or "PageScreenBack"
            or "VendScreen" or "VendPage" or "VendNumpad" or "VendCoinHolder"
            or "PdaScreen" or "ChipPrinterScreen" or "ChipPrinterHopper"
            or "MachineConsoleScreen" or "MachineConsoleLever" or "MachineLeverBase"
            or "MachineConsoleButton1" or "MachineConsoleButton2" or "MachineConsoleButton3" or "MachineConsoleButton4"
            or "MachineConsoleKnob" or "MachineConsoleArmedLamp" or "MachineConsoleGauge" or "MachineConsoleReader"
            or "CarConsoleSteer" or "CarConsoleGas" or "CarConsoleBrake" or "CarConsoleStart" or "CarConsoleReverse" or "CarConsolePlug" or "CarConsoleFuel"
            or "PowerConsoleCable" or "PowerConsoleScreen" or "CommDial" or "CommSpeaker" or "CommScreen"
            or "GravityLever" or "GravityCoil" or "CarTankFuel")
            return true;
        if (id.EndsWith("Coin", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith("View", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith("Mind", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith("Trooper", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith("Magazine", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith("Speedloader", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith("Suppressor", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith("Scope4x", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith("Scope2x", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith("Sling", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("BoardPlate", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("BoardBlock", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("BoardPin", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("BoardWire", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("BoardHook", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("BoardChip", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("BayHousing", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("BayCoverPlate", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("BayScrew", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("BayMount", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("M16", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("M1911", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("ColtPython", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Sword", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Knife", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("BlueHeavy", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("RedBelt", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("PurpleLaser", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("PurplePlasma", StringComparison.OrdinalIgnoreCase))
            return true;
        if (id is "HeadPart" or "TorsoPart" or "ArmPart" or "HandPart" or "LegPart" or "FootPart"
            or "BrainPart" or "HeartPart" or "LungPart" or "LiverPart" or "StomachPart" or "EyePart" or "EarPart"
            or "MachineArm" or "MachineLeg" or "MachineHeart" or "MachineLung")
            return true;

        if (Proto.TryGetEntityPrototype(id) is { } p)
        {
            if (p.Components.ContainsKey("WeaponItem") || p.Components.ContainsKey("Firearm") || p.Components.ContainsKey("CombatMovement")
                || p.Components.ContainsKey("MapInfo") || p.Components.ContainsKey("LevelStamp") || p.Components.ContainsKey("MapSpace")
                || p.Components.ContainsKey("SolarBody") || p.Components.ContainsKey("Planet"))
                return true;
        }
        return false;
    }

    private static (string Bucket, string Faction, Vector3 Size, Vector4 Color, float Mass, bool IsGrid) ClassifyEntityPrototype(string id)
    {
        if (id.StartsWith("ShipDrive", StringComparison.OrdinalIgnoreCase))
            return ("Engine", "Industrial", new(0.65f, 0.55f, 0.75f), new(0.28f, 0.42f, 0.62f, 1f), 110f, false);
        if (id.StartsWith("ShipHelm", StringComparison.OrdinalIgnoreCase))
            return ("Cockpit", "Industrial", new(0.35f, 0.45f, 0.35f), new(0.26f, 0.36f, 0.48f, 1f), 18f, false);
        if (id.Contains("Plane", StringComparison.OrdinalIgnoreCase) || id.Contains("Fighter", StringComparison.OrdinalIgnoreCase) || id.Contains("Shuttle", StringComparison.OrdinalIgnoreCase))
            return ("Cockpit", "Civil", new(1.8f, 1.2f, 2.8f), new(0.30f, 0.40f, 0.52f, 1f), 450f, false);
        if (id.Contains("Buggy", StringComparison.OrdinalIgnoreCase) || id.Contains("Walker", StringComparison.OrdinalIgnoreCase) || id.Contains("SPG", StringComparison.OrdinalIgnoreCase))
            return ("Chassis", id.Contains("Artillery", StringComparison.OrdinalIgnoreCase) ? "Military" : "Civil", new(1.8f, 1.4f, 2.6f), new(0.36f, 0.38f, 0.34f, 1f), 550f, false);
        if (id.StartsWith("Machine", StringComparison.OrdinalIgnoreCase) || id.StartsWith("LooseShell", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("DoorControl", StringComparison.OrdinalIgnoreCase) || id.StartsWith("Comm", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Gravity", StringComparison.OrdinalIgnoreCase) || id.StartsWith("Power", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Frame", StringComparison.OrdinalIgnoreCase))
            return ("Station", "Industrial", new(0.80f, 0.90f, 0.70f), new(0.30f, 0.38f, 0.46f, 1f), 55f, true);
        if (id.Contains("Doodad", StringComparison.OrdinalIgnoreCase) || id.StartsWith("Fitted", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith("Board", StringComparison.OrdinalIgnoreCase) || id.Contains("Chip", StringComparison.OrdinalIgnoreCase)
            || id.Equals("Pulser", StringComparison.OrdinalIgnoreCase) || id.Equals("BayCover", StringComparison.OrdinalIgnoreCase)
            || id.Equals("Pda", StringComparison.OrdinalIgnoreCase))
            return ("Utility", "Industrial", new(0.24f, 0.16f, 0.24f), new(0.22f, 0.48f, 0.36f, 1f), 4f, false);
        if (id.Contains("Metal", StringComparison.OrdinalIgnoreCase) || id.Contains("Glass", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Sealant", StringComparison.OrdinalIgnoreCase) || id.Contains("DoorMotor", StringComparison.OrdinalIgnoreCase)
            || id.Contains("Sheet", StringComparison.OrdinalIgnoreCase) || id.Contains("Rod", StringComparison.OrdinalIgnoreCase))
            return ("Grid", "Civil", new(0.60f, 0.20f, 0.60f), new(0.50f, 0.54f, 0.58f, 1f), 14f, true);
        return ("Utility", "Civil", new(0.35f, 0.30f, 0.35f), new(0.46f, 0.48f, 0.52f, 1f), 8f, false);
    }

    private static string FormatPartLabel(string id)
    {
        var sb = new StringBuilder(id.Length + 6);
        for (int i = 0; i < id.Length; i++)
        {
            char c = id[i];
            if (i > 0 && char.IsUpper(c) && (char.IsLower(id[i - 1]) || (i + 1 < id.Length && char.IsLower(id[i + 1]))))
                sb.Append(' ');
            sb.Append(c);
        }
        return sb.ToString();
    }

    private void ClearStage()
    {
        CancelPlacement();
        if (_hullMetaballEntity.IsAlive()) DespawnEntity(_hullMetaballEntity);
        _hullMetaballEntity = Entity.Null;
        foreach (var p in _parts)
            DespawnHierarchy(p.Live);
        _parts.Clear();
        _selectedPart = -1;
        _hullMetaballDirty = false;

        var stray = new List<Entity>();
        var stageQ = new QueryDescription().WithAll<TransformComponent>().WithNone<WidgetRectComponent>();
        Core.World.Query(in stageQ, (Entity e, ref TransformComponent t) =>
        {
            if (e == _view.Camera || e == _view.Sun) return;
            if ((t.Position - _view.Origin).LengthSquared < 40.0 * 40.0)
                stray.Add(e);
        });
        for (int i = 0; i < stray.Count; i++)
            if (stray[i].IsAlive()) DespawnEntity(stray[i]);
    }

    private void DespawnHierarchy(Entity root)
    {
        if (!root.IsAlive()) return;
        var toDespawn = new List<Entity> { root };
        var parents = new HashSet<Entity> { root };

        if (root.Has<CarComponent>())
        {
            Entity g = root.Get<CarComponent>().Grid;
            if (g.IsAlive() && parents.Add(g)) toDespawn.Add(g);
        }
        if (root.Has<CarTankComponent>())
        {
            Entity g = root.Get<CarTankComponent>().Grid;
            if (g.IsAlive() && parents.Add(g)) toDespawn.Add(g);
        }

        var parentQ = new QueryDescription().WithAll<ParentComponent>();
        var mountedQ = new QueryDescription().WithAll<MountedComponent>();
        var hatchLinkQ = new QueryDescription().WithAll<CraftHatchLinkComponent>();
        bool added = true;
        while (added)
        {
            added = false;
            Core.World.Query(in parentQ, (Entity e, ref ParentComponent pc) =>
            {
                if (parents.Contains(pc.Parent) && parents.Add(e))
                {
                    toDespawn.Add(e);
                    added = true;
                }
            });
            Core.World.Query(in mountedQ, (Entity e, ref MountedComponent mc) =>
            {
                if (parents.Contains(mc.Grid) && parents.Add(e))
                {
                    toDespawn.Add(e);
                    added = true;
                }
            });
            Core.World.Query(in hatchLinkQ, (Entity e, ref CraftHatchLinkComponent hl) =>
            {
                if (parents.Contains(hl.HullEntity) && parents.Add(e))
                {
                    toDespawn.Add(e);
                    added = true;
                }
            });
        }
        for (int i = toDespawn.Count - 1; i >= 0; i--)
            if (toDespawn[i].IsAlive()) DespawnEntity(toDespawn[i]);
    }

    // -------------------------------------------------------------------------
    // KSP-Style Live Ghost Placement, Node Snapping & Symmetry Deduplication
    // -------------------------------------------------------------------------

    private void BeginPlacement(bool pickedUpExisting = false)
    {
        CancelPlacement();
        if (_catalogIndex < 0 || _catalogIndex >= _catalog.Count) return;
        _placing = true;
        _pickedUpExisting = pickedUpExisting;
        _ghostRotOffset = Quaternion.Identity;
        _ghostScaleOffset = Vector3.One;
        if (_catalog[_catalogIndex].Kind == PartKind.Metaball && _hullBlendStyle == ShellSpineStyle.None)
            _hullBlendStyle = ShellSpineStyle.Stamped;
        SpawnGhostEntities();
        SetStatus($"Holding {_catalog[_catalogIndex].Label}: LMB place, Shift+LMB stamp, Q/E/W/S/A/D rotate, F nodes, G grid, X sym, PgUp/Dn plane.");
    }

    private void CancelPlacement()
    {
        _placing = false;
        _pickedUpExisting = false;
        _ghostNodeSnapped = false;
        _ghostParentPartId = -1;
        for (int i = 0; i < _ghostEntities.Count; i++)
            DespawnHierarchy(_ghostEntities[i]);
        _ghostEntities.Clear();
        _ghostTransforms.Clear();
        for (int i = 0; i < _heldChildren.Count; i++)
            DespawnHierarchy(_heldChildren[i].GhostEntity);
        _heldChildren.Clear();
        _uiDirty = true;
    }

    private void SpawnGhostEntities()
    {
        for (int i = 0; i < _ghostEntities.Count; i++)
            DespawnHierarchy(_ghostEntities[i]);
        _ghostEntities.Clear();
        if (_catalogIndex < 0 || _catalogIndex >= _catalog.Count) return;

        var spec = _catalog[_catalogIndex];
        int count = SymmetryCount(_symmetry);
        for (int i = 0; i < count; i++)
        {
            bool slotMirrored = _mirrorHeldX ^ (_symmetry == SymmetryMode.Mirror2 && i == 1);
            Entity g = CreateVisualPartEntity(spec, isGhost: true, useMirrorPair: slotMirrored);
            if (g.IsAlive()) _ghostEntities.Add(g);
        }
        _uiDirty = true;
    }

    private Entity CreateVisualPartEntity(CatalogPart spec, bool isGhost, bool useMirrorPair = false)
    {
        if (spec.Kind == PartKind.Metaball)
        {
            Entity nodeEnt = SpawnEntity();
            AddComponent(nodeEnt, new TransformComponent
            {
                Position = _view.Origin + new Vector3D<double>(0, 1.5, 0),
                Rotation = Quaternion.Identity,
                Scale = Vector3.One
            });
            if (isGhost)
            {
                Span<MetaballMeshBuilder.Ball> single = [new(Vector3.Zero, 0.45f)];
                var (verts, idx) = MetaballMeshBuilder.Build(single, 0.25f, new Vector4(0.30f, 0.95f, 0.55f, 1f), flatShaded: false, resolution: 12);
                uint mesh = verts.Length > 0 ? _meshes.UploadDynamicMesh(verts, idx) : _brushes.CubeMesh(spec.Color);
                if (mesh != 0) AddComponent(nodeEnt, new RenderMeshComponent { MeshId = mesh });
            }
            return nodeEnt;
        }

        string spawnId = (useMirrorPair && !string.IsNullOrEmpty(spec.MirrorPairId) && Proto.HasEntityPrototype(spec.MirrorPairId))
            ? spec.MirrorPairId!
            : spec.Id;
        if (!Proto.HasEntityPrototype(spawnId)) return Entity.Null;
        Entity ent = Proto.SpawnFromPrototype(spawnId);
        if (!ent.IsAlive()) return Entity.Null;

        if (!ent.Has<LoadMeshComponent>() && !ent.Has<RenderMeshComponent>() && !ent.Has<HullCageComponent>() && !ent.Has<FrameGraphComponent>()
            && !ent.Has<TrackAssemblyComponent>() && !ent.Has<WheelAssemblyComponent>() && !ent.Has<WingAssemblyComponent>())
        {
            Vector4 col = isGhost ? Vector4.Lerp(spec.Color, new Vector4(0.30f, 1.0f, 0.55f, 1f), 0.35f) : spec.Color;
            uint mesh = _brushes.CubeMesh(col);
            if (mesh != 0) AddComponent(ent, new RenderMeshComponent { MeshId = mesh });
        }
        if (isGhost && ent.Has<HullCageComponent>())
            ent.Get<HullCageComponent>().Collide = false;
        if (isGhost && ent.Has<FrameGraphComponent>())
            ent.Get<FrameGraphComponent>().Collide = false;
        if (ent.Has<TransformComponent>())
        {
            ref var t = ref ent.Get<TransformComponent>();
            t.Position = _view.Origin + new Vector3D<double>(0, 1.0, 0);
            t.Rotation = Quaternion.Identity;
            t.Scale = ComputeEntityScale(spec, Vector3.One, useMirrorPair);
            t.WorldMatrix = t.LocalMatrix;
        }
        return ent;
    }

    private Vector3 SymmetryOrigin()
    {
        if (_parts.Count > 0)
        {
            // Anchor symmetry axis to the first root part's Y (for Z-Ship) or X/Z (for Y-Tower) when placed on center
            var root = _parts[0];
            return _radialAxisY ? new Vector3(0f, 0f, 0f) : new Vector3(0f, root.Position.Y, 0f);
        }
        return _radialAxisY ? Vector3.Zero : new Vector3(0f, _buildPlaneY, 0f);
    }

    private Vector3 SymmetryAxis() => _radialAxisY ? Vector3.UnitY : Vector3.UnitZ;

    private float CurrentGridStep => _customGridStep;
    private float CurrentAngleStepDeg => _customAngleSnapDeg;

    private void UpdatePlacementGhosts()
    {
        if (!_placing || _ghostEntities.Count == 0 || !_view.Camera.IsAlive() || _catalogIndex < 0 || _catalogIndex >= _catalog.Count) return;
        if (!EditorViewport.TryMouseRay(out Vector3D<double> rayOriginW, out Vector3 rayDir)) return;

        Vector3 rayOrigin = (rayOriginW - _view.Origin).ToFloat();
        var spec = _catalog[_catalogIndex];
        Vector3 effectiveSize = spec.VisualSize * _ghostScaleOffset;

        Vector3 mountPos = Vector3.Zero;
        Quaternion finalRot = _ghostRotOffset;
        bool nodeSnapped = false;
        bool surfaceHit = false;
        Vector3 hitPos = Vector3.Zero;
        Vector3 hitNormal = Vector3.UnitY;
        _ghostParentPartId = -1;

        // STAGE 1: KSP Defined Attach-Node Snapping (when enabled and cursor nears an open attach node on a placed part)
        if (_nodeSnapEnabled && _parts.Count > 0 && spec.Nodes.Count > 0)
        {
            float captureRadius = Math.Clamp(0.28f + _view.Distance * 0.025f, 0.30f, 0.85f);
            float bestRayDist = captureRadius;
            float bestDepth = float.MaxValue;
            int bestPartIdx = -1;
            SnapSocketDef? bestSocket = null;

            for (int i = 0; i < _parts.Count; i++)
            {
                var p = _parts[i];
                if (p.CatalogIndex < 0 || p.CatalogIndex >= _catalog.Count) continue;
                var pSpec = _catalog[p.CatalogIndex];
                var nodes = pSpec.Nodes;
                for (int s = 0; s < nodes.Count; s++)
                {
                    var xSock = FactorySnapMath.TransformSocket(nodes[s], p.UserScale, p.MirroredX);
                    Vector3 nodeWorld = p.Position + Vector3.Transform(xSock.LocalPosition, p.Rotation);
                    float d = FactorySnapMath.RayPointDistance(rayOrigin, rayDir, nodeWorld, out float along);
                    if (d < bestRayDist || (MathF.Abs(d - bestRayDist) < 0.04f && along < bestDepth))
                    {
                        bestRayDist = d;
                        bestDepth = along;
                        bestPartIdx = i;
                        bestSocket = xSock;
                    }
                }
            }

            if (bestPartIdx >= 0 && bestSocket != null)
            {
                var parent = _parts[bestPartIdx];
                _ghostParentPartId = parent.PartId;
                // Scale & mirror child sockets identically to the ghost mesh so sockets meet flush at ANY scale!
                var scaledChildNodes = FactorySnapMath.TransformSockets(spec.Nodes, _ghostScaleOffset, _mirrorHeldX);
                FactorySnapMath.ComputeNodeSnapTransform(
                    parent.Position, parent.Rotation, bestSocket, scaledChildNodes,
                    _ghostRotOffset, spec.IsGridPiece,
                    out mountPos, out finalRot, out hitPos, out hitNormal);
                nodeSnapped = true;
                surfaceHit = true;
            }
        }

        // STAGE 2: Real 3D Face-Sticking onto actual hull/part faces (sloped glacis, curved turrets, fuselages, frames, boxes)
        if (!nodeSnapped)
        {
            float bestT = float.MaxValue;
            int hitPartIdx = -1;
            for (int i = 0; i < _parts.Count; i++)
            {
                var p = _parts[i];
                var pSpec = _catalog[p.CatalogIndex];
                if (RaycastPartSurface(p, pSpec, rayOrigin, rayDir, out float t, out Vector3 pt, out Vector3 n) && t < bestT)
                {
                    bestT = t;
                    hitPos = pt;
                    hitNormal = n;
                    surfaceHit = true;
                    hitPartIdx = i;
                }
            }

            if (surfaceHit && hitPartIdx >= 0)
            {
                _ghostParentPartId = _parts[hitPartIdx].PartId;
                // Align child's local +Y with the exact hit face normal so parts stick flat onto sloped & curved faces!
                Quaternion alignRot = FromToRotation(Vector3.UnitY, hitNormal);
                finalRot = Quaternion.Normalize(alignRot * _ghostRotOffset);

                // Compute exact clearance from child origin to its bottom along the hit normal so it rests FLUSH on the face
                Vector3 childCenterLocal = spec.LocalCenter * _ghostScaleOffset;
                if (_mirrorHeldX) childCenterLocal.X = -childCenterLocal.X;
                Vector3 childHalf = effectiveSize * 0.5f;
                Vector3 localNormal = Vector3.Transform(hitNormal, Quaternion.Inverse(finalRot));
                float bottomExtent = Vector3.Dot(childHalf, Vector3.Abs(localNormal)) - Vector3.Dot(childCenterLocal, localNormal);
                mountPos = hitPos + hitNormal * MathF.Max(0f, bottomExtent);
            }
            else
            {
                // Open hangar build plane (rest the part's bottom cleanly on the build plane)
                Vector3 childCenterLocal = spec.LocalCenter * _ghostScaleOffset;
                float bottomOffset = MathF.Max(0f, effectiveSize.Y * 0.5f - childCenterLocal.Y);
                float planeY = _buildPlaneY + bottomOffset;
                if (MathF.Abs(rayDir.Y) > 1e-4f)
                {
                    float planeT = (_buildPlaneY - rayOrigin.Y) / rayDir.Y;
                    if (planeT > 0.2f && planeT < 80f)
                    {
                        hitPos = rayOrigin + rayDir * planeT;
                        hitPos.X = Math.Clamp(hitPos.X, -24f, 24f);
                        hitPos.Z = Math.Clamp(hitPos.Z, -24f, 24f);
                    }
                    else
                    {
                        hitPos = new Vector3(0f, _buildPlaneY, 0f);
                    }
                }
                else
                {
                    hitPos = new Vector3(0f, _buildPlaneY, 0f);
                }
                hitNormal = Vector3.UnitY;
                float grid = CurrentGridStep;
                if (grid > 1e-5f)
                {
                    hitPos.X = MathF.Round(hitPos.X / grid) * grid;
                    hitPos.Z = MathF.Round(hitPos.Z / grid) * grid;
                }
                mountPos = new Vector3(hitPos.X, planeY, hitPos.Z);
                finalRot = Quaternion.Normalize(_ghostRotOffset);
            }
        }

        _ghostNodeSnapped = nodeSnapped;
        _ghostSurfaceHit = surfaceHit;
        _ghostHitPoint = hitPos;
        _ghostHitNormal = hitNormal;

        // STAGE 3: Symmetry transform generation WITH dead-center & overlap deduplication!
        // When holding a picked-up sub-assembly with attached children, move it as a single coherent subtree!
        int effSymCount = _heldChildren.Count > 0 ? 1 : SymmetryCount(_symmetry);
        bool effMirror = _heldChildren.Count == 0 && _symmetry == SymmetryMode.Mirror2;
        FactorySnapMath.ComputeSymmetryDeduplicated(
            mountPos, finalRot, effectiveSize,
            effSymCount, effMirror,
            SymmetryOrigin(), SymmetryAxis(), _ghostTransforms);

        // Update active ghosts AND hide any surplus ghosts when symmetry collapses dead-center into 1 piece!
        for (int i = 0; i < _ghostEntities.Count; i++)
        {
            Entity g = _ghostEntities[i];
            if (!g.IsAlive() || !g.Has<TransformComponent>()) continue;
            ref var t = ref g.Get<TransformComponent>();
            if (i < _ghostTransforms.Count)
            {
                bool slotMirrored = _mirrorHeldX ^ _ghostTransforms[i].Mirrored;
                t.Position = _view.Origin + _ghostTransforms[i].Position.ToDouble();
                t.Rotation = _ghostTransforms[i].Rotation;
                t.Scale = ComputeEntityScale(spec, _ghostScaleOffset, slotMirrored);
            }
            else
            {
                // Collapsed dead-center into fewer pieces: park extra ghosts out of view
                t.Position = _view.Origin + new Vector3D<double>(0, -10000, 0);
                t.Scale = Vector3.Zero;
            }
            t.WorldMatrix = t.LocalMatrix;
        }

        // Keep any cascading picked-up child ghosts rigidly locked to the held parent ghost!
        if (_heldChildren.Count > 0 && _ghostTransforms.Count > 0)
        {
            Vector3 rootPos = _ghostTransforms[0].Position;
            Quaternion rootRot = _ghostTransforms[0].Rotation;
            for (int c = 0; c < _heldChildren.Count; c++)
            {
                var ch = _heldChildren[c];
                if (!ch.GhostEntity.IsAlive() || !ch.GhostEntity.Has<TransformComponent>()) continue;
                ref var ct = ref ch.GhostEntity.Get<TransformComponent>();
                ct.Position = _view.Origin + (rootPos + Vector3.Transform(ch.RelPosition, rootRot)).ToDouble();
                ct.Rotation = Quaternion.Normalize(rootRot * ch.RelRotation);
                ct.Scale = ComputeEntityScale(_catalog[ch.CatalogIndex], ch.UserScale, ch.MirroredX);
                ct.WorldMatrix = ct.LocalMatrix;
            }
        }
    }

    private static Vector3 ComputeEntityScale(CatalogPart spec, Vector3 userScale, bool mirroredX = false)
    {
        Vector3 s = spec.BaseProtoScale * userScale;
        // Parts with a dedicated mirrored mesh prototype keep positive X scale;
        // generic single-mesh parts flip X scale so ANY part mirrors cleanly without needing a duplicate L/R asset!
        if (mirroredX && string.IsNullOrEmpty(spec.MirrorPairId))
            s.X = -MathF.Abs(s.X);
        return s;
    }

    private void CommitPlacement(bool keepPlacing)
    {
        if (!_placing || _ghostTransforms.Count == 0 || _catalogIndex < 0 || _catalogIndex >= _catalog.Count) return;
        var spec = _catalog[_catalogIndex];
        int groupId = _nextSymmetryGroupId++;
        SymmetryMode effectiveSym = _ghostTransforms.Count <= 1 ? SymmetryMode.Single : _symmetry;
        int firstIdx = -1;
        int mergedCount = 0;
        int restoredChildren = 0;
        float mergeDist = FactorySnapMath.MergeRadius(spec.VisualSize * _ghostScaleOffset);

        for (int i = 0; i < _ghostTransforms.Count; i++)
        {
            var placement = _ghostTransforms[i];
            bool slotMirrored = _mirrorHeldX ^ placement.Mirrored;
            string effectiveProtoId = (slotMirrored && !string.IsNullOrEmpty(spec.MirrorPairId) && Proto.HasEntityPrototype(spec.MirrorPairId))
                ? spec.MirrorPairId!
                : spec.Id;

            // Overlap deduplication: if an identical piece already sits right on top of this spot, merge into ONE!
            int existingOverlap = FindOverlappingSamePart(effectiveProtoId, placement.Position, mergeDist);
            if (existingOverlap >= 0)
            {
                var existing = _parts[existingOverlap];
                existing.Position = placement.Position;
                existing.Rotation = placement.Rotation;
                existing.UserScale = _ghostScaleOffset;
                existing.MirroredX = slotMirrored;
                existing.Scale = ComputeEntityScale(spec, _ghostScaleOffset, slotMirrored);
                existing.ParentPartId = _ghostParentPartId;
                SyncPartTransform(existing);
                if (firstIdx < 0) firstIdx = existingOverlap;
                mergedCount++;
                continue;
            }

            int idx = SpawnPart(_catalogIndex, placement.Position, placement.Rotation, groupId, effectiveSym, i, _ghostScaleOffset, slotMirrored, _ghostParentPartId);
            if (idx >= 0 && firstIdx < 0) firstIdx = idx;
        }

        // Re-attach any cascading child sub-assembly that was picked up along with this parent!
        if (_heldChildren.Count > 0 && firstIdx >= 0 && _ghostTransforms.Count > 0)
        {
            var rootPart = _parts[firstIdx];
            var idRemap = new Dictionary<int, int>();
            int oldRootId = _heldChildren[0].OldParentPartId;
            // Find the root ID that all direct children pointed to (the picked parent's old ID)
            foreach (var ch in _heldChildren)
                if (!_heldChildren.Any(o => o.OldPartId == ch.OldParentPartId)) { oldRootId = ch.OldParentPartId; break; }
            idRemap[oldRootId] = rootPart.PartId;

            for (int c = 0; c < _heldChildren.Count; c++)
            {
                var ch = _heldChildren[c];
                Vector3 childPos = rootPart.Position + Vector3.Transform(ch.RelPosition, rootPart.Rotation);
                Quaternion childRot = Quaternion.Normalize(rootPart.Rotation * ch.RelRotation);
                int mappedParent = idRemap.GetValueOrDefault(ch.OldParentPartId, rootPart.PartId);
                int childIdx = SpawnPart(ch.CatalogIndex, childPos, childRot, _nextSymmetryGroupId++, SymmetryMode.Single, 0, ch.UserScale, ch.MirroredX, mappedParent);
                if (childIdx >= 0)
                {
                    idRemap[ch.OldPartId] = _parts[childIdx].PartId;
                    restoredChildren++;
                }
            }
        }

        if (firstIdx >= 0) _selectedPart = firstIdx;
        _hullMetaballDirty = true;

        if (!keepPlacing) CancelPlacement();
        string symInfo = _ghostTransforms.Count == 1 && _symmetry != SymmetryMode.Single
            ? "1x Center-Merged"
            : SymmetryLabel(effectiveSym);
        string mergeNote = mergedCount > 0 ? $" (merged {mergedCount} duplicate)" : "";
        string childNote = restoredChildren > 0 ? $" + {restoredChildren} attached child{(restoredChildren == 1 ? "" : "ren")}" : "";
        string hullTip = firstIdx >= 0 && _parts[firstIdx].Live.IsAlive() && _parts[firstIdx].Live.Has<HullCageComponent>()
            ? " — Press H to Sculpt vertices/faces!"
            : "";
        SetStatus($"Placed {spec.Label} ({symInfo}){childNote}{mergeNote}.{hullTip}");
    }

    private int FindOverlappingSamePart(string protoId, Vector3 pos, float mergeDist)
    {
        float distSq = mergeDist * mergeDist;
        for (int i = 0; i < _parts.Count; i++)
        {
            if (string.Equals(_parts[i].ProtoId, protoId, StringComparison.OrdinalIgnoreCase)
                && Vector3.DistanceSquared(_parts[i].Position, pos) <= distSq)
                return i;
        }
        return -1;
    }

    private int SpawnPart(int catalogIdx, Vector3 localPos, Quaternion rot, int symGroupId, SymmetryMode symMode, int symSlot, Vector3? userScaleOverride = null, bool mirroredX = false, int parentPartId = -1)
    {
        var spec = _catalog[catalogIdx];
        Entity e = CreateVisualPartEntity(spec, isGhost: false, useMirrorPair: mirroredX);
        if (!e.IsAlive()) return -1;

        Vector3 userScale = userScaleOverride ?? _ghostScaleOffset;
        Vector3 scale = ComputeEntityScale(spec, userScale, mirroredX);
        if (e.Has<TransformComponent>())
        {
            ref var t = ref e.Get<TransformComponent>();
            t.Position = _view.Origin + localPos.ToDouble();
            t.Rotation = rot;
            t.Scale = scale;
            t.WorldMatrix = t.LocalMatrix;
        }
        string savedProtoId = (mirroredX && !string.IsNullOrEmpty(spec.MirrorPairId) && Proto.HasEntityPrototype(spec.MirrorPairId))
            ? spec.MirrorPairId!
            : spec.Id;
        _parts.Add(new PlacedPart
        {
            PartId = _nextPartId++,
            ParentPartId = parentPartId,
            ProtoId = savedProtoId,
            CatalogIndex = catalogIdx,
            Kind = spec.Kind,
            IsGridPiece = spec.IsGridPiece,
            Position = localPos,
            Rotation = rot,
            Scale = scale,
            UserScale = userScale,
            MirroredX = mirroredX,
            BaseVisualSize = spec.VisualSize,
            Live = e,
            SymmetryGroupId = symGroupId,
            Symmetry = symMode,
            SymmetrySlot = symSlot,
            MassKg = spec.Mass,
            ThrustN = spec.Thrust,
            LiftN = spec.Lift
        });
        return _parts.Count - 1;
    }

    /// <summary>Collects the PartIds of all descendants attached beneath the given seed PartIds (cascading parent->child).</summary>
    private HashSet<int> CollectDescendantPartIds(IEnumerable<int> seedIds)
    {
        var ids = new HashSet<int>(seedIds);
        bool added = true;
        while (added)
        {
            added = false;
            for (int i = 0; i < _parts.Count; i++)
                if (_parts[i].ParentPartId >= 0 && ids.Contains(_parts[i].ParentPartId) && ids.Add(_parts[i].PartId))
                    added = true;
        }
        return ids;
    }

    private void DeleteSelectedPart()
    {
        if (_selectedPart < 0 || _selectedPart >= _parts.Count) return;
        int groupId = _parts[_selectedPart].SymmetryGroupId;
        var seeds = new List<int>();
        for (int i = 0; i < _parts.Count; i++)
            if (_parts[i].SymmetryGroupId == groupId) seeds.Add(_parts[i].PartId);

        var cascadeIds = CollectDescendantPartIds(seeds);
        int removed = 0;
        for (int i = _parts.Count - 1; i >= 0; i--)
        {
            if (cascadeIds.Contains(_parts[i].PartId))
            {
                DespawnHierarchy(_parts[i].Live);
                _parts.RemoveAt(i);
                removed++;
            }
        }

        _selectedPart = Math.Min(_selectedPart, _parts.Count - 1);
        _sculptVertexIdx = -1;
        _sculptFaceIdx = -1;
        _hullMetaballDirty = true;
        SetStatus(removed > 1 ? $"Removed part + {removed - 1} attached/symmetry part(s) (cascading)." : "Removed part.");
    }

    private bool TryPickPlacedPart()
    {
        if (_parts.Count == 0 || !EditorViewport.TryMouseRay(out Vector3D<double> rayOriginW, out Vector3 rayDir))
            return false;

        Vector3 rayOrigin = (rayOriginW - _view.Origin).ToFloat();
        float bestT = float.MaxValue;
        int bestIdx = -1;

        for (int i = 0; i < _parts.Count; i++)
        {
            var p = _parts[i];
            var pSpec = _catalog[p.CatalogIndex];
            if (RaycastPartSurface(p, pSpec, rayOrigin, rayDir, out float t, out _, out _) && t < bestT)
            {
                bestT = t;
                bestIdx = i;
            }
        }

        if (bestIdx >= 0)
        {
            if (!_gizmoMode)
            {
                var picked = _parts[bestIdx];
                _catalogIndex = picked.CatalogIndex;
                _symmetry = picked.Symmetry;
                Quaternion savedRot = picked.Rotation;
                Vector3 savedUserScale = picked.UserScale;
                bool savedMirror = picked.MirroredX;
                Vector3 pickedPos = picked.Position;
                Quaternion invPickedRot = Quaternion.Inverse(picked.Rotation);

                // Collect cascading descendant children of the picked part (and symmetry group siblings)
                var rootSeeds = new List<int> { picked.PartId };
                var symSeeds = new List<int>();
                for (int i = 0; i < _parts.Count; i++)
                    if (_parts[i].SymmetryGroupId == picked.SymmetryGroupId) symSeeds.Add(_parts[i].PartId);

                var directSubtreeIds = CollectDescendantPartIds(rootSeeds);
                var allRemovedIds = CollectDescendantPartIds(symSeeds);

                // Snapshot every descendant child attached to the picked parent so they ride along as a live KSP sub-assembly!
                var capturedChildren = new List<HeldChildSubpart>();
                for (int i = 0; i < _parts.Count; i++)
                {
                    var p = _parts[i];
                    if (p.PartId == picked.PartId || !directSubtreeIds.Contains(p.PartId)) continue;
                    capturedChildren.Add(new HeldChildSubpart
                    {
                        OldPartId = p.PartId,
                        OldParentPartId = p.ParentPartId,
                        CatalogIndex = p.CatalogIndex,
                        ProtoId = p.ProtoId,
                        RelPosition = Vector3.Transform(p.Position - pickedPos, invPickedRot),
                        RelRotation = Quaternion.Normalize(invPickedRot * p.Rotation),
                        UserScale = p.UserScale,
                        MirroredX = p.MirroredX
                    });
                }

                for (int i = _parts.Count - 1; i >= 0; i--)
                {
                    if (allRemovedIds.Contains(_parts[i].PartId))
                    {
                        DespawnHierarchy(_parts[i].Live);
                        _parts.RemoveAt(i);
                    }
                }
                _selectedPart = -1;
                _hullMetaballDirty = true;
                _mirrorHeldX = savedMirror;
                BeginPlacement(pickedUpExisting: true);
                _ghostRotOffset = savedRot;
                _ghostScaleOffset = savedUserScale;

                // Spawn live visual ghost entities for every cascading child so you see the whole sub-assembly moving!
                for (int c = 0; c < capturedChildren.Count; c++)
                {
                    var ch = capturedChildren[c];
                    ch.GhostEntity = CreateVisualPartEntity(_catalog[ch.CatalogIndex], isGhost: true, useMirrorPair: ch.MirroredX);
                    _heldChildren.Add(ch);
                }

                string subMsg = _heldChildren.Count > 0 ? $" (+{_heldChildren.Count} attached children)" : "";
                SetStatus($"Picked up {_catalog[_catalogIndex].Label}{subMsg}: LMB to re-stick onto any face/node, Del to delete all.");
            }
            else
            {
                _selectedPart = bestIdx;
                bool isHull = _parts[bestIdx].Live.IsAlive() && _parts[bestIdx].Live.Has<HullCageComponent>();
                SetStatus(isHull
                    ? $"Selected {_catalog[_parts[bestIdx].CatalogIndex].Label} (Gizmo mode). Drag arrows, or press H to Sculpt Hull vertices/faces!"
                    : $"Selected {_catalog[_parts[bestIdx].CatalogIndex].Label} (Gizmo mode). Drag arrows (children follow), or press 1 for Pick-Up.");
            }
            return true;
        }
        return false;
    }

    private void SyncSymmetryGroup(PlacedPart leader)
    {
        if (leader.Symmetry == SymmetryMode.Single) return;

        Vector3 origin = SymmetryOrigin();
        Vector3 axis = SymmetryAxis();
        Vector3 basePos = leader.Position;
        Quaternion baseRot = leader.Rotation;
        if (leader.Symmetry == SymmetryMode.Mirror2 && leader.SymmetrySlot == 1)
        {
            basePos = basePos with { X = 2f * origin.X - basePos.X };
            baseRot = FactorySnapMath.MirrorQuaternionX(baseRot);
        }
        else if (leader.SymmetrySlot > 0)
        {
            int n = SymmetryCount(leader.Symmetry);
            float invAngle = -MathF.Tau * leader.SymmetrySlot / n;
            Quaternion invQ = Quaternion.CreateFromAxisAngle(axis, invAngle);
            Vector3 rel = basePos - origin;
            basePos = Vector3.Transform(rel, invQ) + origin;
            baseRot = Quaternion.Normalize(invQ * baseRot);
        }

        var targets = new List<FactorySnapMath.SymmetryPlacement>(6);
        Vector3 size = leader.BaseVisualSize * leader.Scale;
        FactorySnapMath.ComputeSymmetryDeduplicated(
            basePos, baseRot, size,
            SymmetryCount(leader.Symmetry), leader.Symmetry == SymmetryMode.Mirror2,
            origin, axis, targets);

        // If dragged dead-center so symmetry collapsed to 1 piece, collapse siblings into the leader!
        if (targets.Count == 1)
        {
            leader.Position = targets[0].Position;
            leader.Rotation = targets[0].Rotation;
            leader.Symmetry = SymmetryMode.Single;
            leader.SymmetrySlot = 0;
            SyncPartTransform(leader);
            for (int i = _parts.Count - 1; i >= 0; i--)
            {
                if (_parts[i] != leader && _parts[i].SymmetryGroupId == leader.SymmetryGroupId)
                {
                    DespawnHierarchy(_parts[i].Live);
                    _parts.RemoveAt(i);
                }
            }
            _selectedPart = _parts.IndexOf(leader);
            SetStatus($"Collapsed overlapping symmetry group into 1 centered {_catalog[leader.CatalogIndex].Label}.");
            return;
        }

        for (int i = 0; i < _parts.Count; i++)
        {
            var sibling = _parts[i];
            if (sibling == leader || sibling.SymmetryGroupId != leader.SymmetryGroupId) continue;
            if (sibling.SymmetrySlot < 0 || sibling.SymmetrySlot >= targets.Count) continue;
            sibling.Position = targets[sibling.SymmetrySlot].Position;
            sibling.Rotation = targets[sibling.SymmetrySlot].Rotation;
            sibling.UserScale = leader.UserScale;
            sibling.Scale = ComputeEntityScale(_catalog[sibling.CatalogIndex], sibling.UserScale, sibling.MirroredX);
            SyncPartTransform(sibling);
        }
    }

    // -------------------------------------------------------------------------
    // Real Triangulated SDF Metaball Hull Fairing (Optional)
    // -------------------------------------------------------------------------

    private void RebuildHullMetaballMesh()
    {
        _hullMetaballDirty = false;
        if (_hullBlendStyle == ShellSpineStyle.None || _parts.Count == 0)
        {
            if (_hullMetaballEntity.IsAlive()) DespawnEntity(_hullMetaballEntity);
            _hullMetaballEntity = Entity.Null;
            return;
        }

        var balls = new List<MetaballMeshBuilder.Ball>(_parts.Count);
        for (int i = 0; i < _parts.Count; i++)
        {
            var p = _parts[i];
            if (p.Kind == PartKind.Metaball)
            {
                balls.Add(new MetaballMeshBuilder.Ball(p.Position, Vector3.Max(p.Scale * 0.45f, new Vector3(0.12f))));
            }
            else
            {
                Vector3 rootPos = Vector3.Lerp(new Vector3(0f, p.Position.Y, p.Position.Z), p.Position, 0.55f);
                float rad = Math.Clamp(MathF.Min(p.BaseVisualSize.X, p.BaseVisualSize.Y) * 0.42f, 0.28f, 0.65f);
                balls.Add(new MetaballMeshBuilder.Ball(rootPos, rad));
            }
        }

        float blendK = _hullBlendStyle switch
        {
            ShellSpineStyle.Grown => 0.65f,
            ShellSpineStyle.Stamped => 0.42f,
            ShellSpineStyle.Machined => 0.24f,
            _ => 0.40f
        };
        Vector4 color = _hullBlendStyle switch
        {
            ShellSpineStyle.Grown => new(0.24f, 0.48f, 0.42f, 1f),
            ShellSpineStyle.Stamped => new(0.28f, 0.34f, 0.42f, 1f),
            ShellSpineStyle.Machined => new(0.36f, 0.38f, 0.42f, 1f),
            _ => new(0.30f, 0.35f, 0.40f, 1f)
        };

        var (verts, indices) = MetaballMeshBuilder.Build(
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(balls),
            blendK,
            color,
            flatShaded: _hullBlendStyle == ShellSpineStyle.Machined,
            resolution: 18);

        if (verts.Length == 0 || indices.Length == 0) return;

        uint meshId = _meshes.UploadDynamicMesh(verts, indices);
        if (meshId == 0) return;

        if (!_hullMetaballEntity.IsAlive())
        {
            _hullMetaballEntity = SpawnEntity();
            AddComponent(_hullMetaballEntity, new TransformComponent
            {
                Position = _view.Origin,
                Rotation = Quaternion.Identity,
                Scale = Vector3.One
            });
            AddComponent(_hullMetaballEntity, new RenderMeshComponent { MeshId = meshId });
        }
        else
        {
            if (_hullMetaballEntity.Has<RenderMeshComponent>())
                _hullMetaballEntity.Get<RenderMeshComponent>().MeshId = meshId;
            else
                AddComponent(_hullMetaballEntity, new RenderMeshComponent { MeshId = meshId });
        }

        ref var mt = ref _hullMetaballEntity.Get<TransformComponent>();
        mt.Position = _view.Origin;
        mt.Rotation = Quaternion.Identity;
        mt.Scale = Vector3.One;
        mt.WorldMatrix = mt.LocalMatrix;
    }

    private void SaveAsCraftMap()
    {
        _designName = ReadLiveCraftName();
        SyncLivePartsFromStage();
        var doc = new MapDocument();
        var settings = doc.Add(MapDocument.SettingsPrototype);
        Proto.Edit(settings, (ref Asswipe.Shared.Components.Maps.MapInfoComponent info) => info.Name = _designName);

        // Compute tight hull bounds for ShipComponent so the saved Craft Map can be spawned cleanly via F7 -> Crafts!
        if (_parts.Count > 0)
        {
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (var p in _parts)
            {
                Vector3 half = p.BaseVisualSize * p.Scale * 0.5f;
                min = Vector3.Min(min, p.Position - half);
                max = Vector3.Max(max, p.Position + half);
            }
            Vector3 center = (min + max) * 0.5f;
            Vector3 size = Vector3.Max(max - min, Vector3.One);
            Proto.Edit(settings, (ref ShipComponent ship) => { ship.HullCenter = center; ship.HullSize = size; });
        }

        int savedEntities = 0;
        int savedBoards = 0;
        foreach (var part in _parts)
        {
            if (part.Kind != PartKind.Entity || !Proto.HasEntityPrototype(part.ProtoId)) continue;
            // Never allow LevelStamp/MapSpace inside a Craft Map (prevents map dependency chains!).
            if (part.Live.IsAlive() && (part.Live.Has<LevelStampComponent>() || part.Live.Has<MapSpaceComponent>())) continue;
            var pe = doc.Add(part.ProtoId);
            var pos = part.Position.ToDouble();
            var scl = part.Scale;
            Proto.Edit(pe, (ref TransformComponent t) => { t.Position = pos; t.Scale = scl; });
            Proto.SetEuler(pe, QuaternionExtensions.ToEulerZYX(part.Rotation) * (180f / MathF.PI));

            // Persist live circuit wiring & machine bus edits made while flying as Aghost!
            if (part.Live.IsAlive())
            {
                if (part.Live.Has<BoardComponent>())
                {
                    var liveBoard = part.Live.Get<BoardComponent>();
                    Proto.Edit(pe, (ref BoardComponent b) => { b.Parts = liveBoard.Parts; b.Wires = liveBoard.Wires; });
                    savedBoards++;
                }
                if (part.Live.Has<DataPortComponent>())
                {
                    var dp = part.Live.Get<DataPortComponent>();
                    Proto.Edit(pe, (ref DataPortComponent c) => c = dp);
                }
                if (part.Live.Has<RadioTransceiverComponent>())
                {
                    var rt = part.Live.Get<RadioTransceiverComponent>();
                    Proto.Edit(pe, (ref RadioTransceiverComponent c) => c = rt);
                }
                if (part.Live.Has<HullCageComponent>())
                {
                    ref var hc = ref part.Live.Get<HullCageComponent>();
                    CraftDesign.SyncHullData(ref hc);
                    string? preset = hc.Preset;
                    string? data = hc.Data;
                    bool collide = hc.Collide;
                    Proto.Edit(pe, (ref HullCageComponent c) => { c.Preset = preset; c.Data = data; c.Collide = collide; });
                }
                if (part.Live.Has<FrameGraphComponent>())
                {
                    ref var fg = ref part.Live.Get<FrameGraphComponent>();
                    CraftDesign.SyncFrameData(ref fg);
                    string? preset = fg.Preset;
                    string? data = fg.Data;
                    bool collide = fg.Collide;
                    Proto.Edit(pe, (ref FrameGraphComponent c) => { c.Preset = preset; c.Data = data; c.Collide = collide; });
                }
                if (part.Live.Has<ExteriorCameraPodComponent>())
                {
                    var pod = part.Live.Get<ExteriorCameraPodComponent>();
                    Proto.Edit(pe, (ref ExteriorCameraPodComponent c) => c = pod);
                }
                if (part.Live.Has<InteriorViewScreenComponent>())
                {
                    var scr = part.Live.Get<InteriorViewScreenComponent>();
                    Proto.Edit(pe, (ref InteriorViewScreenComponent c) => { c.Channel = scr.Channel; c.Label = scr.Label; c.Size = scr.Size; c.ShowReticle = scr.ShowReticle; c.PowerOn = scr.PowerOn; });
                }
            }
            savedEntities++;
        }

        if (!CraftFiles.TrySave(_designName, doc, Proto, out _, out string error))
        {
            SetStatus($"Craft save blocked: {error}");
            return;
        }
        BuildDesignBrowser();
        SetStatus($"Saved Craft '{_designName}' -> Assets/Crafts ({savedEntities} entities, {savedBoards} wired boards). Callable in F7 -> Crafts!");
    }

    private void SaveAsPrototype()
    {
        _designName = ReadLiveCraftName();
        var sb = new StringBuilder();
        sb.AppendLine("# Authored in the Factory Floor Editor (continuous HullCages, FrameGraphs, Running Gear & Parts).");
        sb.AppendLine("- type: entity");
        sb.AppendLine($"  id: {_designName}");
        sb.AppendLine("  components:");
        sb.AppendLine("  - type: Transform");
        sb.AppendLine("    position: [0, 0, 0]");
        if (_hullBlendStyle != ShellSpineStyle.None)
        {
            sb.AppendLine("  - type: HullMetaball");
            sb.AppendLine($"    style: {_hullBlendStyle}");
        }

        var entities = _parts.Where(p => p.Kind == PartKind.Entity).ToList();

        if (entities.Count > 0)
        {
            sb.AppendLine("  - type: Assembly");
            sb.AppendLine("    parts:");
            foreach (var part in entities)
            {
                Vector3 rel = part.Position;
                float yawDeg = QuaternionExtensions.ToEulerZYX(part.Rotation).Y * (180f / MathF.PI);
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "    - {{ proto: {0}, at: [{1:0.###}, {2:0.###}, {3:0.###}], turn: {4:0.##} }}",
                    part.ProtoId, rel.X, rel.Y, rel.Z, yawDeg));
            }
        }

        string dir = Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Prototypes"))
            ? Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Prototypes", "Entities", "Custom")
            : Path.Combine(AppContext.BaseDirectory, "Assets", "Prototypes", "Entities", "Custom");

        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"{_designName}.yml");
        File.WriteAllText(path, sb.ToString());
        BuildDesignBrowser();
        SetStatus($"Saved Prototype '{_designName}.yml' ({entities.Count} parts).");
    }

    // -------------------------------------------------------------------------
    // Design Browser & Loader (Vehicles, Ships, Stations, Consoles, Stamps)
    // -------------------------------------------------------------------------

    private void BuildDesignBrowser()
    {
        _designs.Clear();

        // 1. All Craft / Vehicle Blueprint Maps in Assets/Crafts (Shuttle, Plane, ParkourBarge, and user-saved Crafts!)
        foreach (var c in CraftFiles.List().Where(e => e.Valid))
            _designs.Add(new DesignEntry(c.Id, "CRAFT", c.Path, IsMap: true));

        // 2. Built-in Vehicles & Aircraft prototypes
        string[] vehicles = ["Buggy", "TrackedBuggy", "MechWalker", "HoverBuggy", "PlanetaryArtillerySPG", "LightScoutPlane", "OrbitalShuttle"];
        foreach (var v in vehicles)
            if (Proto.HasEntityPrototype(v)) _designs.Add(new DesignEntry(v, "VEHICLE", v, IsMap: false));

        // 3. Built-in Consoles & Machines
        string[] consoles = ["ShipHelm", "MachineConsole", "DoorControlConsole", "PowerConsole", "GravityConsole", "CommConsole", "ChipPrinter", "CarConsole", "VendingMachine"];
        foreach (var c in consoles)
            if (Proto.HasEntityPrototype(c)) _designs.Add(new DesignEntry(c, "CONSOLE", c, IsMap: false));

        // 4. Custom Entity Prototypes
        string customDir = Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Prototypes", "Entities", "Custom"))
            ? Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Prototypes", "Entities", "Custom")
            : Path.Combine(AppContext.BaseDirectory, "Assets", "Prototypes", "Entities", "Custom");
        if (Directory.Exists(customDir))
            foreach (var f in Directory.EnumerateFiles(customDir, "*.yml").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                string id = Path.GetFileNameWithoutExtension(f);
                if (Proto.HasEntityPrototype(id) && !_designs.Any(d => d.Name.Equals(id, StringComparison.OrdinalIgnoreCase)))
                    _designs.Add(new DesignEntry(id, "CUSTOM", id, IsMap: false));
            }

        if (_designs.Count > 0) _designIndex = Math.Clamp(_designIndex, 0, _designs.Count - 1);
    }

    private int EnsureCatalogEntryForEntity(string protoId)
    {
        if (_catalogById.TryGetValue(protoId, out int idx)) return idx;
        var part = new CatalogPart
        {
            Id = protoId,
            Label = protoId,
            Bucket = "Station",
            Faction = "Civil",
            Kind = PartKind.Entity,
            Mass = 80f,
            VisualSize = new Vector3(0.9f, 0.9f, 0.9f),
            Color = new Vector4(0.45f, 0.50f, 0.56f, 1f),
            Nodes = FactorySnapMath.GenerateDefaultNodes(new Vector3(0.9f, 0.9f, 0.9f))
        };
        idx = _catalog.Count;
        _catalogById[protoId] = idx;
        _catalog.Add(part);
        return idx;
    }

    private void LoadSelectedDesign()
    {
        if (_designs.Count == 0) { SetStatus("No designs found to load."); return; }
        var design = _designs[_designIndex];
        ClearStage();
        _designName = design.Name;
        SetText(_craftNameInput, _designName);
        _ghostScaleOffset = Vector3.One;
        _mirrorHeldX = false;

        if (design.IsMap) LoadMapDesign(design.Source, Vector3.Zero, Quaternion.Identity);
        else LoadEntityDesign(design.Source);

        FrameLoadedCraft();
        _hullMetaballDirty = true;
        _uiDirty = true;
        SetStatus($"Loaded [{design.KindTag}] '{design.Name}' ({_parts.Count} editable parts). Click any part to pick up/edit.");
    }

    private void LoadEntityDesign(string protoId)
    {
        if (!Proto.HasEntityPrototype(protoId)) return;
        Entity temp = Proto.SpawnFromPrototype(protoId);
        if (!temp.IsAlive()) return;

        bool expanded = false;
        if (temp.Has<AssemblyComponent>() && temp.Get<AssemblyComponent>().Parts is { Count: > 0 } assembled)
        {
            foreach (var ap in assembled)
            {
                if (string.IsNullOrWhiteSpace(ap.Proto) || !Proto.HasEntityPrototype(ap.Proto)) continue;
                int cIdx = EnsureCatalogEntryForEntity(ap.Proto);
                Quaternion rot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, ap.Turn * (MathF.PI / 180f));
                SpawnPart(cIdx, ap.At, rot, _nextSymmetryGroupId++, SymmetryMode.Single, 0);
            }
            expanded = true;
        }

        DespawnHierarchy(temp);

        if (!expanded)
        {
            int cIdx = EnsureCatalogEntryForEntity(protoId);
            var spec = _catalog[cIdx];
            SpawnPart(cIdx, new Vector3(0f, spec.VisualSize.Y * 0.5f, 0f), Quaternion.Identity, _nextSymmetryGroupId++, SymmetryMode.Single, 0);
        }
    }

    private void LoadMapDesign(string path, Vector3 importOffset, Quaternion importRot)
    {
        if (!File.Exists(path)) return;
        MapDocument doc;
        try { doc = MapSerializer.Load(path); }
        catch (Exception ex) { SetStatus($"Failed to read map: {ex.Message}"); return; }

        foreach (var entry in doc.Entities)
        {
            if (string.IsNullOrWhiteSpace(entry.Proto) || entry.Proto is "MapSettings" or "PlayerSpawn" or "ArenaSpawn" or "Sun" or "Sky" or "Planet")
                continue;
            // Never import nested LevelStamp or MapSpace indirections into a Craft (prevents map dependency chains!).
            if (MapDependencyGuard.IsMapReference(entry, Proto)) continue;
            if (!Proto.HasEntityPrototype(entry.Proto)) continue;

            Entity temp = Proto.SpawnMapEntity(entry, _view.Origin + importOffset.ToDouble(), importRot.IsIdentity ? null : importRot);
            if (!temp.IsAlive()) continue;

            Vector3 localOrigin = temp.Has<TransformComponent>() ? (temp.Get<TransformComponent>().Position - _view.Origin).ToFloat() : importOffset;
            Quaternion localRot = temp.Has<TransformComponent>() ? Quaternion.Normalize(temp.Get<TransformComponent>().Rotation) : importRot;
            Vector3 localScale = temp.Has<TransformComponent>() ? temp.Get<TransformComponent>().Scale : Vector3.One;

            // Keep the spawned MapEntity alive directly so all custom HullCages, FrameGraphs, BoardComponent wires/parts, DataPorts, Radios & Sensors stay intact!
            int cIdx = EnsureCatalogEntryForEntity(entry.Proto);
            var spec = _catalog[cIdx];
            if (!temp.Has<LoadMeshComponent>() && !temp.Has<RenderMeshComponent>() && !temp.Has<HullCageComponent>() && !temp.Has<FrameGraphComponent>()
                && !temp.Has<TrackAssemblyComponent>() && !temp.Has<WheelAssemblyComponent>() && !temp.Has<WingAssemblyComponent>())
            {
                uint mesh = _brushes.CubeMesh(spec.Color);
                if (mesh != 0) AddComponent(temp, new RenderMeshComponent { MeshId = mesh });
            }
            Vector3 baseS = Vector3.Max(Vector3.Abs(spec.BaseProtoScale), new Vector3(0.01f));
            Vector3 uScale = Vector3.Max(Vector3.Abs(localScale) / baseS, new Vector3(0.05f));
            _parts.Add(new PlacedPart
            {
                ProtoId = spec.Id,
                CatalogIndex = cIdx,
                Kind = PartKind.Entity,
                IsGridPiece = spec.IsGridPiece,
                Position = localOrigin,
                Rotation = localRot,
                Scale = localScale,
                UserScale = uScale,
                MirroredX = localScale.X < 0f,
                BaseVisualSize = spec.VisualSize,
                Live = temp,
                SymmetryGroupId = _nextSymmetryGroupId++,
                Symmetry = SymmetryMode.Single,
                SymmetrySlot = 0,
                MassKg = spec.Mass,
                ThrustN = spec.Thrust,
                LiftN = spec.Lift
            });
        }
    }

    private void FrameLoadedCraft()
    {
        if (_parts.Count == 0) return;
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < _parts.Count; i++)
        {
            Vector3 half = _parts[i].BaseVisualSize * _parts[i].Scale * 0.5f;
            min = Vector3.Min(min, _parts[i].Position - half);
            max = Vector3.Max(max, _parts[i].Position + half);
        }
        Vector3 center = (min + max) * 0.5f;
        float radius = MathF.Max(1.2f, (max - min).Length() * 0.5f);
        _view.FocusOffset = center;
        _view.Distance = Math.Clamp(radius * 2.2f, 2.8f, 120f);
    }

    private void RollOutToProvingGround()
    {
        SaveAsCraftMap();
        Detach();
        _screens.Show(string.Empty);
        _singlePlayer.Play("Sky");
        SetStatus("Rolled out to Sky! Press F7 -> Crafts to spawn your saved craft.");
    }

    private void HandleAction(string action)
    {
        if (action == "factory:palette-trash")
        {
            if (_placing) { CancelPlacement(); SetStatus("Deleted held part into palette."); }
            return;
        }
        if (action.StartsWith("factory:type:", StringComparison.Ordinal))
        {
            if (_placing) { CancelPlacement(); SetStatus("Deleted held part into palette."); return; }
            _activeTypeFilter = action["factory:type:".Length..];
            _pageIndex = 0;
            RebuildBucketSlots();
            SetStatus($"Category: {_activeTypeFilter} [{_activeFactionFilter}] ({_filteredIndices.Count} parts)");
            return;
        }
        if (action.StartsWith("factory:faction:", StringComparison.Ordinal))
        {
            if (_placing) { CancelPlacement(); SetStatus("Deleted held part into palette."); return; }
            _activeFactionFilter = action["factory:faction:".Length..];
            _pageIndex = 0;
            RebuildBucketSlots();
            SetStatus($"Category: {_activeTypeFilter} [{_activeFactionFilter}] ({_filteredIndices.Count} parts)");
            return;
        }
        if (action.StartsWith("factory:slot:", StringComparison.Ordinal)
            && int.TryParse(action.AsSpan("factory:slot:".Length), out int slotIdx))
        {
            if (_placing) { CancelPlacement(); SetStatus("Deleted held part into palette."); return; }
            int listIdx = _pageIndex * _paletteSlots.Length + slotIdx;
            if (listIdx >= 0 && listIdx < _filteredIndices.Count)
            {
                _catalogIndex = _filteredIndices[listIdx];
                BeginPlacement();
            }
            return;
        }

        switch (action)
        {
            case "factory:design-prev":
                if (_designs.Count > 0) { _designIndex = (_designIndex - 1 + _designs.Count) % _designs.Count; _uiDirty = true; }
                break;
            case "factory:design-next":
                if (_designs.Count > 0) { _designIndex = (_designIndex + 1) % _designs.Count; _uiDirty = true; }
                break;
            case "factory:design-load":
                LoadSelectedDesign();
                break;
            case "factory:page-prev":
                if (_pageIndex > 0) { _pageIndex--; RebuildBucketSlots(); }
                break;
            case "factory:page-next":
            {
                int maxPage = Math.Max(0, (_filteredIndices.Count - 1) / _paletteSlots.Length);
                if (_pageIndex < maxPage) { _pageIndex++; RebuildBucketSlots(); }
                break;
            }
            case "factory:new-craft":
                ClearStage();
                _designName = $"NewCraft_{_designs.Count + 1}";
                SetText(_craftNameInput, _designName);
                _ghostScaleOffset = Vector3.One;
                _mirrorHeldX = false;
                SetStatus($"Started new craft '{_designName}'. Edit the Name box above, build, and Save Craft Map!");
                break;
            case "factory:mirror-toggle":
                _mirrorHeldX = !_mirrorHeldX;
                if (_placing)
                {
                    SpawnGhostEntities();
                    SetStatus($"Mirror Part: {(_mirrorHeldX ? "ON (Flipped X)" : "OFF")} (M)");
                }
                else if (_selectedPart >= 0 && _selectedPart < _parts.Count)
                {
                    ToggleMirrorOnSelectedPart();
                }
                else
                {
                    SetStatus($"Mirror Part: {(_mirrorHeldX ? "ON (next placed part flipped X)" : "OFF")} (M)");
                }
                break;
            case "factory:clear-all":
                ClearStage();
                SetStatus("Cleared hangar bay.");
                break;
            case "factory:part-delete":
                if (_placing) { CancelPlacement(); SetStatus("Deleted held part."); }
                else DeleteSelectedPart();
                break;
            case "factory:tool-toggle":
                _gizmoMode = !_gizmoMode;
                if (_gizmoMode && _placing) CancelPlacement();
                SetStatus(_gizmoMode ? "Tool: 3D Gizmo Move/Rotate (2)" : "Tool: KSP Place / Click-to-Pick-Up (1)");
                break;
            case "factory:symmetry":
                _symmetry = (SymmetryMode)(((int)_symmetry + 1) % 5);
                if (_placing) SpawnGhostEntities();
                SetStatus($"Symmetry: {SymmetryLabel(_symmetry)} (X)");
                break;
            case "factory:axis":
                _radialAxisY = !_radialAxisY;
                SetStatus(_radialAxisY ? "Symmetry Axis: Y-Axis (Tower / Station)" : "Symmetry Axis: Z-Axis (Ship / Aircraft)");
                break;
            case "factory:node-snap":
                _nodeSnapEnabled = !_nodeSnapEnabled;
                SetStatus(_nodeSnapEnabled ? "Attach Nodes: ON + Free Placement (F)" : "Attach Nodes: OFF — Free Placement Only (F)");
                break;
            case "factory:grid-step":
                _gridStepIndex = (_gridStepIndex + 1) % GridStepOptions.Length;
                _customGridStep = GridStepOptions[_gridStepIndex];
                Gizmo.MoveSnap = _customGridStep;
                SetStatus(_customGridStep > 0f ? $"Grid Step: {_customGridStep:0.###} m (G)" : "Grid Step: FREE (G)");
                break;
            case "factory:snap":
                _angleSnapIndex = (_angleSnapIndex + 1) % AngleSnapOptions.Length;
                _customAngleSnapDeg = AngleSnapOptions[_angleSnapIndex];
                Gizmo.RotateSnapDegrees = _customAngleSnapDeg > 0f ? _customAngleSnapDeg : 5f;
                SetStatus(_customAngleSnapDeg > 0f ? $"Angle Snap: {_customAngleSnapDeg:0}° (C)" : "Angle Snap: Free 5° (C)");
                break;
            case "factory:hull-sculpt":
                ToggleHullSculptMode();
                break;
            case "factory:hull-subdiv":
                EditSelectedHullSubdivision();
                break;
            case "factory:hull-thick-up":
                EditSelectedHullThickness(+0.010f);
                break;
            case "factory:hull-thick-dn":
                EditSelectedHullThickness(-0.010f);
                break;
            case "factory:hull-paint-mat":
                CycleAndPaintSelectedHullMaterial();
                break;
            case "factory:hull-sector":
                CycleSelectedHullFaceSector();
                break;
            case "factory:hull-uv2":
                CycleSelectedHullDetailScale();
                break;
            case "factory:overlays":
                _showVectors = !_showVectors;
                _uiDirty = true;
                break;
            case "factory:aghost":
                ToggleAghostMode();
                break;
            case "factory:spawn-menu":
                _spawnMenu.Toggle();
                break;
            case "factory:save-proto":
                SaveAsPrototype();
                break;
            case "factory:save-craft":
            case "factory:save-stamp":
                SaveAsCraftMap();
                break;
            case "factory:rollout":
                RollOutToProvingGround();
                break;
            case "factory:close":
                _screens.Show("EditorSelector");
                break;
        }
    }

    private void HandleInput()
    {
        if (!Input.IsKeyboardCapturedByUi)
        {
            if (Input.IsKeyPressedRaw(Key.Number1)) { _gizmoMode = false; SetStatus("Tool: KSP Place / Click-to-Pick-Up (1)"); }
            else if (Input.IsKeyPressedRaw(Key.Number2)) { _gizmoMode = true; if (_placing) CancelPlacement(); SetStatus("Tool: 3D Gizmo Move/Rotate (2)"); }
            else if (Input.IsKeyPressedRaw(Key.T)) HandleAction("factory:aghost");
            else if (Input.IsKeyPressedRaw(Key.X)) HandleAction("factory:symmetry");
            else if (Input.IsKeyPressedRaw(Key.V)) HandleAction("factory:axis");
            else if (Input.IsKeyPressedRaw(Key.F)) HandleAction("factory:node-snap");
            else if (Input.IsKeyPressedRaw(Key.G)) HandleAction("factory:grid-step");
            else if (Input.IsKeyPressedRaw(Key.C)) HandleAction("factory:snap");
            else if (Input.IsKeyPressedRaw(Key.PageUp))
            {
                _buildPlaneY = MathF.Min(20f, _buildPlaneY + (CurrentGridStep > 0f ? CurrentGridStep : 0.5f));
                SetStatus($"Build Plane Height: {_buildPlaneY:0.##} m");
            }
            else if (Input.IsKeyPressedRaw(Key.PageDown))
            {
                _buildPlaneY = MathF.Max(0f, _buildPlaneY - (CurrentGridStep > 0f ? CurrentGridStep : 0.5f));
                SetStatus($"Build Plane Height: {_buildPlaneY:0.##} m");
            }
            else if (Input.IsKeyPressedRaw(Key.M)) HandleAction("factory:mirror-toggle");
            else if (Input.IsKeyPressedRaw(Key.H)) HandleAction("factory:hull-sculpt");
            else if (Input.IsKeyPressedRaw(Key.U)) HandleAction("factory:hull-subdiv");
            else if (Input.IsKeyPressedRaw(Key.P)) HandleAction("factory:hull-paint-mat");
            else if (Input.IsKeyPressedRaw(Key.O)) HandleAction("factory:hull-sector");
            else if (Input.IsKeyPressedRaw(Key.B))
            {
                _hullBlendStyle = (ShellSpineStyle)(((int)_hullBlendStyle + 1) % 4);
                _hullMetaballDirty = true;
                SetStatus($"Hull SDF Metaball Fairing: {_hullBlendStyle} (B)");
            }
            else if (Input.IsKeyPressedRaw(Key.Delete) || Input.IsKeyPressedRaw(Key.Backspace)) HandleAction("factory:part-delete");
            else if (Input.IsKeyPressedRaw(Key.Escape))
            {
                if (_placing) { CancelPlacement(); SetStatus(_pickedUpExisting ? "Deleted held part." : "Cancelled placement."); }
                else HandleAction("factory:close");
            }
            else if (Input.IsKeyPressedRaw(Key.Tab) && _parts.Count > 0)
            {
                _selectedPart = (_selectedPart + 1) % _parts.Count;
                _uiDirty = true;
            }

            if (_placing)
            {
                float stepDeg = CurrentAngleStepDeg > 0f ? CurrentAngleStepDeg : 5f;
                float step = stepDeg * (MathF.PI / 180f);
                if (Input.IsKeyPressedRaw(Key.Q)) _ghostRotOffset = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ,  step) * _ghostRotOffset);
                if (Input.IsKeyPressedRaw(Key.E)) _ghostRotOffset = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -step) * _ghostRotOffset);
                if (Input.IsKeyPressedRaw(Key.W)) _ghostRotOffset = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX,  step) * _ghostRotOffset);
                if (Input.IsKeyPressedRaw(Key.S)) _ghostRotOffset = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, -step) * _ghostRotOffset);
                if (Input.IsKeyPressedRaw(Key.A)) _ghostRotOffset = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY,  step) * _ghostRotOffset);
                if (Input.IsKeyPressedRaw(Key.D)) _ghostRotOffset = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, -step) * _ghostRotOffset);
                if (Input.IsKeyPressedRaw(Key.R)) { _ghostRotOffset = Quaternion.Identity; _ghostScaleOffset = Vector3.One; }
                if (Input.IsKeyPressedRaw(Key.LeftBracket) || Input.IsKeyPressedRaw(Key.Minus)) _ghostScaleOffset = Vector3.Max(_ghostScaleOffset * 0.85f, new Vector3(0.25f));
                if (Input.IsKeyPressedRaw(Key.RightBracket) || Input.IsKeyPressedRaw(Key.Equal)) _ghostScaleOffset = Vector3.Min(_ghostScaleOffset * 1.18f, new Vector3(5.0f));
            }
        }

        if (!Input.IsMouseCapturedByUi)
        {
            if (_placing)
            {
                if (Input.IsMouseButtonPressed(MouseButton.Left))
                {
                    bool keepPlacing = Input.IsKeyDown(Key.ShiftLeft) || Input.IsKeyDown(Key.ShiftRight);
                    CommitPlacement(keepPlacing);
                }
                return;
            }
        }

        // Interactive Sprocket-style Hull Sculpt Mode (H): drag vertices & faces directly with the 3D Gizmo!
        if (_hullSculptMode && !_placing && TryGetSelectedHull(out var sculptPart, out var sculptCage) && _view.Camera.IsAlive())
        {
            if (HandleHullSculptInput(sculptPart, sculptCage))
                return;
        }

        bool gizmoMoved = false;
        if (_gizmoMode && !_hullSculptMode && _selectedPart >= 0 && _selectedPart < _parts.Count && _view.Camera.IsAlive())
        {
            var part = _parts[_selectedPart];
            Vector3 oldPos = part.Position;
            Quaternion oldRot = part.Rotation;
            Vector3D<double> worldPos = _view.Origin + part.Position.ToDouble();
            Quaternion rot = part.Rotation;
            Vector3 scl = part.Scale;
            Vector3D<double> eye = _view.Camera.Get<TransformComponent>().Position;

            if (Gizmo.Update(ref worldPos, ref rot, ref scl, eye, !Input.IsMouseCapturedByUi))
            {
                gizmoMoved = true;
                var pSpec = _catalog[part.CatalogIndex];
                part.Position = (worldPos - _view.Origin).ToFloat();
                part.Rotation = rot;
                Vector3 baseS = Vector3.Max(Vector3.Abs(pSpec.BaseProtoScale), new Vector3(0.01f));
                part.UserScale = Vector3.Clamp(Vector3.Abs(scl) / baseS, new Vector3(0.15f), new Vector3(8.0f));
                part.Scale = ComputeEntityScale(pSpec, part.UserScale, part.MirroredX);
                SyncPartTransform(part);

                // Cascade rigid transform delta to ALL descendant children attached to this parent!
                Quaternion deltaRot = Quaternion.Normalize(part.Rotation * Quaternion.Inverse(oldRot));
                var descIds = CollectDescendantPartIds([part.PartId]);
                for (int i = 0; i < _parts.Count; i++)
                {
                    var child = _parts[i];
                    if (child.PartId == part.PartId || !descIds.Contains(child.PartId)) continue;
                    child.Position = part.Position + Vector3.Transform(child.Position - oldPos, deltaRot);
                    child.Rotation = Quaternion.Normalize(deltaRot * child.Rotation);
                    SyncPartTransform(child);
                }

                SyncSymmetryGroup(part);
                _hullMetaballDirty = true;
                _uiDirty = true;
            }
        }

        if (!gizmoMoved && !Gizmo.Dragging && !Input.IsMouseCapturedByUi && Input.IsMouseButtonPressed(MouseButton.Left))
            TryPickPlacedPart();
    }

    private void SyncPartTransform(PlacedPart part)
    {
        if (!part.Live.IsAlive() || !part.Live.Has<TransformComponent>()) return;
        ref var t = ref part.Live.Get<TransformComponent>();
        t.Position = _view.Origin + part.Position.ToDouble();
        t.Rotation = part.Rotation;
        t.Scale = part.Scale;
        t.WorldMatrix = t.LocalMatrix;
    }

    private void DrawOverlay()
    {
        if (!_overlay.IsAlive() || !_view.Camera.IsAlive()) return;
        _view.BeginDots(_overlay);

        // Calibrated Hangar Bay Grid (1m spacing, 24m x 24m)
        for (int i = -12; i <= 12; i++)
        {
            var cX = i == 0 ? AxisZColor : GridColor;
            var cZ = i == 0 ? AxisXColor : GridColor;
            _view.Pen.Line(_view.Origin + new Vector3D<double>(i, 0.01, -12), _view.Origin + new Vector3D<double>(i, 0.01, 12), cX, i == 0 ? 2f : 1f);
            _view.Pen.Line(_view.Origin + new Vector3D<double>(-12, 0.01, i), _view.Origin + new Vector3D<double>(12, 0.01, i), cZ, i == 0 ? 2f : 1f);
        }

        // Glowing green KSP attach-node balls on placed parts while holding a part with Node Snap enabled!
        if (_placing && _nodeSnapEnabled && _parts.Count > 0)
        {
            int drawnNodes = 0;
            for (int i = 0; i < _parts.Count && drawnNodes < 120; i++)
            {
                var p = _parts[i];
                if (p.CatalogIndex < 0 || p.CatalogIndex >= _catalog.Count) continue;
                var pSpec = _catalog[p.CatalogIndex];
                for (int s = 0; s < pSpec.Nodes.Count && drawnNodes < 120; s++)
                {
                    var xSock = FactorySnapMath.TransformSocket(pSpec.Nodes[s], p.UserScale, p.MirroredX);
                    Vector3 nodeW = p.Position + Vector3.Transform(xSock.LocalPosition, p.Rotation);
                    bool isActiveSnap = _ghostNodeSnapped && Vector3.DistanceSquared(nodeW, _ghostHitPoint) < 0.01f;
                    _view.Pen.Point(_view.Origin + nodeW.ToDouble(), isActiveSnap ? NodeSnapColor : NodeIdleColor, isActiveSnap ? 12f : 6.5f);
                    drawnNodes++;
                }
            }
        }

        // Live placement reticle + symmetry markers
        if (_placing && _ghostTransforms.Count > 0)
        {
            Vector4 col = _ghostNodeSnapped ? NodeSnapColor : _ghostSurfaceHit ? GhostHitColor : GhostFreeColor;
            Vector3D<double> hitW = _view.Origin + _ghostHitPoint.ToDouble();
            _view.Pen.Point(hitW, col, 10f);
            _view.Pen.Line(hitW, hitW + _ghostHitNormal.ToDouble() * 0.70, col, 2.5f);
            for (int i = 0; i < _ghostTransforms.Count; i++)
                _view.Pen.Point(_view.Origin + _ghostTransforms[i].Position.ToDouble(), col, 7.5f);
        }

        // Live CoM / CoL / CoT overlays (only when parts exist — no phantom 1400 kg!)
        if (_showVectors && _parts.Count > 0)
        {
            ComputeCenters(out Vector3 com, out float totalMass, out Vector3 col, out float totalLift, out Vector3 cot, out float totalThrust);
            if (totalMass > 0.1f) DrawMarker(_view.Origin + com.ToDouble(), 0.35f, ComColor);
            if (totalLift > 1f) DrawMarker(_view.Origin + col.ToDouble(), 0.30f, ColColor);
            if (totalThrust > 1f)
            {
                var cotW = _view.Origin + cot.ToDouble();
                DrawMarker(cotW, 0.30f, CotColor);
                _view.Pen.Line(cotW, cotW + new Vector3D<double>(0, 0, -1.6), CotColor, 3f);
            }
        }

        // Hull Sculpt Mode wireframe + clickable vertex/face handles + 3D vertex/face Gizmo!
        if (_hullSculptMode && !_placing && TryGetSelectedHull(out var scPart, out var scCage))
        {
            DrawHullSculptOverlay(scPart, scCage);
        }
        else if (_gizmoMode && !_placing && _selectedPart >= 0 && _selectedPart < _parts.Count)
        {
            var p = _parts[_selectedPart];
            Vector3D<double> eye = _view.Camera.Get<TransformComponent>().Position;
            Gizmo.Draw(_view.Pen, _view.Origin + p.Position.ToDouble(), p.Rotation, eye);
            _view.Pen.Point(_view.Origin + p.Position.ToDouble(), SelectColor, 10f);
        }

        _view.EndDots();
    }

    private void DrawMarker(Vector3D<double> p, float r, Vector4 color)
    {
        _view.Pen.Point(p, color, 12f);
        _view.Pen.Line(p - new Vector3D<double>(r, 0, 0), p + new Vector3D<double>(r, 0, 0), color, 2.5f);
        _view.Pen.Line(p - new Vector3D<double>(0, r, 0), p + new Vector3D<double>(0, r, 0), color, 2.5f);
        _view.Pen.Line(p - new Vector3D<double>(0, 0, r), p + new Vector3D<double>(0, 0, r), color, 2.5f);
    }

    private void ComputeCenters(out Vector3 com, out float mass, out Vector3 col, out float lift, out Vector3 cot, out float thrust)
    {
        mass = 0f;
        Vector3 massSum = Vector3.Zero;
        lift = 0f;
        Vector3 liftSum = Vector3.Zero;
        thrust = 0f;
        Vector3 thrustSum = Vector3.Zero;

        for (int i = 0; i < _parts.Count; i++)
        {
            var p = _parts[i];
            mass += p.MassKg;
            massSum += p.Position * p.MassKg;
            if (p.LiftN > 0f) { lift += p.LiftN; liftSum += p.Position * p.LiftN; }
            if (p.ThrustN > 0f) { thrust += p.ThrustN; thrustSum += p.Position * p.ThrustN; }
        }

        com = mass > 1e-3f ? massSum / mass : Vector3.Zero;
        col = lift > 1e-3f ? liftSum / lift : Vector3.Zero;
        cot = thrust > 1e-3f ? thrustSum / thrust : Vector3.Zero;
    }

    private void RefreshUi()
    {
        _uiDirty = false;
        ComputeCenters(out _, out float mass, out _, out float lift, out _, out float thrust);
        SetText(_statusLabel, _statusText);
        if (_designs.Count > 0)
        {
            var d = _designs[_designIndex];
            SetText(_designLabel, $"Design: [{d.KindTag}] {d.Name} ({_designIndex + 1}/{_designs.Count})");
            SetText(_loadDesignBtn, $"Load {d.Name}");
        }
        else SetText(_designLabel, $"Design: {_designName}");
        SetText(_aghostBtn, _aghostMode ? "Exit Aghost (T)" : "Aghost Wire (T)");
        SetText(_symLabel, $"Sym: {SymmetryLabel(_symmetry)} (X)");
        SetText(_axisLabel, _radialAxisY ? "Axis: Y-Tower (V)" : "Axis: Z-Ship (V)");
        SetText(_nodeSnapLabel, _nodeSnapEnabled ? "Nodes: ON+Free (F)" : "Nodes: Free Only (F)");
        SetText(_mirrorBtn, _mirrorHeldX ? "Mirror Part: ON (M)" : "Mirror Part: OFF (M)");
        SetText(_toolLabel, _gizmoMode ? "Tool: Gizmo (1/2)" : "Tool: Pick-Up (1/2)");
        SetText(_overlaysLabel, _showVectors ? "CoM/CoL/CoT: ON" : "CoM/CoL/CoT: OFF");
        SetText(_hullSculptBtn, _hullSculptMode ? "Sculpt Hull: ON (H)" : "Sculpt Hull: OFF (H)");
        SetText(_hullMatBtn, $"Paint UV1: {_paintMaterial} (P)");
        if (TryGetSelectedHull(out _, out var selCage))
        {
            string mode = selCage.SubdivisionLevel switch { 0 => "Hard Facet", 1 => "Cast 1x", _ => "Smooth 2x" };
            SetText(_hullSubdivBtn, $"Hull: {mode} (U)");
            SetText(_hullSectorBtn, $"Sector/Cutout (O) [{selCage.Faces.Count}f]");
        }
        else
        {
            SetText(_hullSubdivBtn, "Hull: Smooth/Hard (U)");
            SetText(_hullSectorBtn, "Face Sector/Hatch (O)");
        }
        SetText(_statsLabel, $"Mass: {mass:0} kg | Parts: {_parts.Count} | Thrust: {thrust:0} N | Lift: {lift:0} N");
        if (_interaction.FocusedWidget != _scaleInput)
        {
            Vector3 shownScale = (!_placing && _selectedPart >= 0 && _selectedPart < _parts.Count)
                ? _parts[_selectedPart].UserScale
                : _ghostScaleOffset;
            SetText(_scaleInput, FormatScale(shownScale));
        }
        if (_interaction.FocusedWidget != _gridInput)
            SetText(_gridInput, CurrentGridStep > 0f ? $"{CurrentGridStep:0.##}" : "0");
        if (_interaction.FocusedWidget != _angleInput)
            SetText(_angleInput, $"{CurrentAngleStepDeg:0.#}");
    }

    private void RebuildBucketSlots()
    {
        _filteredIndices.Clear();
        for (int i = 0; i < _catalog.Count; i++)
        {
            var p = _catalog[i];
            bool typeOk = string.Equals(_activeTypeFilter, "All", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(p.Bucket, _activeTypeFilter, StringComparison.OrdinalIgnoreCase);
            bool factionOk = string.Equals(_activeFactionFilter, "All", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(p.Faction, _activeFactionFilter, StringComparison.OrdinalIgnoreCase);
            if (typeOk && factionOk)
                _filteredIndices.Add(i);
        }

        int totalPages = Math.Max(1, (_filteredIndices.Count + _paletteSlots.Length - 1) / _paletteSlots.Length);
        _pageIndex = Math.Clamp(_pageIndex, 0, totalPages - 1);
        SetText(_bucketTitleLabel, $"{_activeTypeFilter.ToUpperInvariant()} [{_activeFactionFilter.ToUpperInvariant()}] ({_filteredIndices.Count}) {_pageIndex + 1}/{totalPages}");

        int start = _pageIndex * _paletteSlots.Length;
        for (int s = 0; s < _paletteSlots.Length; s++)
        {
            Entity w = _paletteSlots[s];
            if (!w.IsAlive()) continue;
            int listIdx = start + s;
            bool show = listIdx < _filteredIndices.Count;
            if (w.Has<WidgetComponent>()) w.Get<WidgetComponent>().Visible = show;
            if (show)
            {
                var item = _catalog[_filteredIndices[listIdx]];
                if (w.Has<WidgetImageComponent>())
                    w.Get<WidgetImageComponent>().Icon = item.Kind == PartKind.Metaball ? "CarBodyFender" : item.Id;
                SetText(w, string.Empty);
            }
        }
        _uiDirty = true;
    }

    private void UpdateHoverTooltip()
    {
        if (!_hoverTooltip.IsAlive() || !_hoverTooltip.Has<WidgetComponent>()) return;
        Entity hovered = _interaction.HoveredWidget;
        int slot = -1;
        if (hovered.IsAlive())
        {
            for (int i = 0; i < _paletteSlots.Length; i++)
                if (_paletteSlots[i] == hovered) { slot = i; break; }
        }
        int listIdx = slot >= 0 ? _pageIndex * _paletteSlots.Length + slot : -1;
        if (listIdx < 0 || listIdx >= _filteredIndices.Count)
        {
            _hoverTooltip.Get<WidgetComponent>().Visible = false;
            return;
        }
        var item = _catalog[_filteredIndices[listIdx]];
        _hoverTooltip.Get<WidgetComponent>().Visible = true;
        SetText(_tooltipTitle, item.Label);
        string perf = item.Thrust > 0f ? $" | Thrust {item.Thrust:0}N" : item.Lift > 0f ? $" | Lift {item.Lift:0}N" : "";
        string mirrorNote = !string.IsNullOrEmpty(item.MirrorPairId) ? " | Mirrorable (M)" : "";
        SetText(_tooltipSub, $"{item.Bucket} [{item.Faction}] | {item.Mass:0}kg{perf}{mirrorNote}\nSize {item.VisualSize.X:0.##}x{item.VisualSize.Y:0.##}x{item.VisualSize.Z:0.##}m");
        if (_hoverTooltip.Has<WidgetRectComponent>())
        {
            Vector2 m = Input.MousePosition;
            float maxX = MathF.Max(100f, Input.FramebufferSize.X - 250f);
            float maxY = MathF.Max(60f, Input.FramebufferSize.Y - 76f);
            _hoverTooltip.Get<WidgetRectComponent>().Position = new Vector2(Math.Clamp(m.X + 16f, 8f, maxX), Math.Clamp(m.Y + 12f, 8f, maxY));
        }
    }

    private void ToggleMirrorOnSelectedPart()
    {
        var part = _parts[_selectedPart];
        var spec = _catalog[part.CatalogIndex];
        part.MirroredX = !part.MirroredX;
        if (!string.IsNullOrEmpty(spec.MirrorPairId) && Proto.HasEntityPrototype(spec.MirrorPairId))
        {
            // Respawn with mirrored mesh prototype so outward normals stay clean
            DespawnHierarchy(part.Live);
            part.Live = CreateVisualPartEntity(spec, isGhost: false, useMirrorPair: part.MirroredX);
            part.ProtoId = part.MirroredX ? spec.MirrorPairId! : spec.Id;
        }
        part.Scale = ComputeEntityScale(spec, part.UserScale, part.MirroredX);
        SyncPartTransform(part);
        _hullMetaballDirty = true;
        SetStatus($"Mirrored {spec.Label}: {(part.MirroredX ? "ON" : "OFF")} (M)");
    }

    // -------------------------------------------------------------------------
    // Sprocket-Style Hull Cage Live Editing (Smooth/Hard, Thickness, UV1 Paint, Sectors, Metric UV2)
    // -------------------------------------------------------------------------

    private bool TryGetSelectedHull(out PlacedPart part, out HullCage cage)
    {
        part = null!;
        cage = null!;
        if (_selectedPart >= 0 && _selectedPart < _parts.Count)
        {
            var p = _parts[_selectedPart];
            if (p.Live.IsAlive() && p.Live.Has<HullCageComponent>())
            {
                ref var hc = ref p.Live.Get<HullCageComponent>();
                var c = CraftDesign.ResolveHull(ref hc);
                if (c != null) { part = p; cage = c; return true; }
            }
        }
        for (int i = _parts.Count - 1; i >= 0; i--)
        {
            var p = _parts[i];
            if (p.Live.IsAlive() && p.Live.Has<HullCageComponent>())
            {
                ref var hc = ref p.Live.Get<HullCageComponent>();
                var c = CraftDesign.ResolveHull(ref hc);
                if (c != null) { _selectedPart = i; part = p; cage = c; return true; }
            }
        }
        return false;
    }

    private int TryPickHullFace(PlacedPart part, HullCage cage)
    {
        if (!EditorViewport.TryMouseRay(out Vector3D<double> rayOriginW, out Vector3 rayDir)) return -1;
        Vector3 localOrigin = (rayOriginW - _view.Origin).ToFloat() - part.Position;
        Quaternion invRot = Quaternion.Inverse(part.Rotation);
        Vector3 o = Vector3.Transform(localOrigin, invRot);
        Vector3 d = Vector3.Transform(rayDir, invRot);
        Vector3 invS = new(
            MathF.Abs(part.Scale.X) > 1e-4f ? 1f / part.Scale.X : 1f,
            MathF.Abs(part.Scale.Y) > 1e-4f ? 1f / part.Scale.Y : 1f,
            MathF.Abs(part.Scale.Z) > 1e-4f ? 1f / part.Scale.Z : 1f);
        o *= invS;
        d = Vector3.Normalize(d * invS);
        return cage.RaycastArmor(o, d, 200f, out var hit) ? hit.FaceIndex : -1;
    }

    private void EditSelectedHullSubdivision()
    {
        if (!TryGetSelectedHull(out var part, out var cage)) { SetStatus("Place or select a Hull Cage part first."); return; }
        cage.SubdivisionLevel = (cage.SubdivisionLevel + 1) % 3;
        float crease = cage.SubdivisionLevel == 0 ? 1f : cage.SubdivisionLevel == 1 ? 0.35f : 0.08f;
        cage.SetAllEdgeCreases(crease);
        cage.ComputeMassProperties(out float massKg, out _, out _, out _);
        part.MassKg = massKg;
        _uiDirty = true;
        string mode = cage.SubdivisionLevel switch { 0 => "Hard Faceted (0x)", 1 => "Cast Rounded (1x)", _ => "Smooth Cast (2x)" };
        SetStatus($"Hull '{part.ProtoId}' -> {mode}, mass {part.MassKg:0} kg.");
    }

    private void ToggleHullSculptMode()
    {
        if (_placing) CancelPlacement();
        if (!TryGetSelectedHull(out var part, out var cage))
        {
            _hullSculptMode = false;
            SetStatus("Place a procedural Hull Cage (e.g. Armor Plate, Sherman Hull, Plane Fuselage, Boat Hull, Station Ring) first, then press H to sculpt!");
            return;
        }
        _hullSculptMode = !_hullSculptMode;
        _sculptVertexIdx = -1;
        _sculptFaceIdx = -1;
        _uiDirty = true;
        SetStatus(_hullSculptMode
            ? $"HULL SCULPT ON ('{part.ProtoId}', {cage.Vertices.Count}v / {cage.Faces.Count}f): Click any yellow VERTEX or cyan FACE to drag with 3D Gizmo! U=Smooth/Hard, P=Paint UV1, O=Hatch/Glass, H=Exit."
            : "Exited Hull Sculpt mode.");
    }

    private Vector3D<double> HullLocalToWorld(PlacedPart part, Vector3 localPos) =>
        _view.Origin + (part.Position + Vector3.Transform(localPos * part.Scale, part.Rotation)).ToDouble();

    private Vector3 HullWorldToLocal(PlacedPart part, Vector3D<double> worldPos)
    {
        Vector3 rel = (worldPos - _view.Origin).ToFloat() - part.Position;
        Vector3 unrot = Vector3.Transform(rel, Quaternion.Inverse(part.Rotation));
        return new Vector3(
            MathF.Abs(part.Scale.X) > 1e-4f ? unrot.X / part.Scale.X : unrot.X,
            MathF.Abs(part.Scale.Y) > 1e-4f ? unrot.Y / part.Scale.Y : unrot.Y,
            MathF.Abs(part.Scale.Z) > 1e-4f ? unrot.Z / part.Scale.Z : unrot.Z);
    }

    private static Vector3 FaceCentroid(HullCage cage, int faceIdx)
    {
        var verts = cage.Faces[faceIdx].Vertices;
        Vector3 sum = Vector3.Zero;
        for (int i = 0; i < verts.Length; i++) sum += cage.Vertices[verts[i]].Position;
        return verts.Length > 0 ? sum / verts.Length : Vector3.Zero;
    }

    private bool HandleHullSculptInput(PlacedPart part, HullCage cage)
    {
        Vector3D<double> eye = _view.Camera.Get<TransformComponent>().Position;
        bool gizmoUsed = false;

        // 1. Active vertex 3D Gizmo drag (with optional X-mirror symmetry when Symmetry == Mirror2!)
        if (_sculptVertexIdx >= 0 && _sculptVertexIdx < cage.Vertices.Count)
        {
            Vector3 oldLocal = cage.Vertices[_sculptVertexIdx].Position;
            Vector3D<double> vWorld = HullLocalToWorld(part, oldLocal);
            Quaternion dummyRot = part.Rotation;
            Vector3 dummyScl = Vector3.One;
            if (Gizmo.Update(ref vWorld, ref dummyRot, ref dummyScl, eye, !Input.IsMouseCapturedByUi))
            {
                gizmoUsed = true;
                Vector3 newLocal = HullWorldToLocal(part, vWorld);
                Vector3 delta = newLocal - oldLocal;
                var hv = cage.Vertices[_sculptVertexIdx];
                hv.Position = newLocal;
                cage.Vertices[_sculptVertexIdx] = hv;
                // Mirror across local X=0 when 2x Mirror symmetry is active so tank hulls & fuselages stay symmetric!
                if (_symmetry == SymmetryMode.Mirror2 && MathF.Abs(oldLocal.X) > 0.04f)
                {
                    Vector3 mirrorTarget = oldLocal with { X = -oldLocal.X };
                    for (int m = 0; m < cage.Vertices.Count; m++)
                    {
                        if (m == _sculptVertexIdx) continue;
                        if (Vector3.DistanceSquared(cage.Vertices[m].Position, mirrorTarget) < 0.02f * 0.02f)
                        {
                            var mv = cage.Vertices[m];
                            mv.Position += delta with { X = -delta.X };
                            cage.Vertices[m] = mv;
                            break;
                        }
                    }
                }
                cage.MarkDirty();
                cage.ComputeMassProperties(out float massKg, out _, out _, out _);
                part.MassKg = massKg;
                _uiDirty = true;
                return true;
            }
        }
        // 2. Active face 3D Gizmo drag (moves all vertices of the face together — push/pull slopes & roofs!)
        else if (_sculptFaceIdx >= 0 && _sculptFaceIdx < cage.Faces.Count)
        {
            Vector3 oldCenter = FaceCentroid(cage, _sculptFaceIdx);
            Vector3D<double> fWorld = HullLocalToWorld(part, oldCenter);
            Quaternion dummyRot = part.Rotation;
            Vector3 dummyScl = Vector3.One;
            if (Gizmo.Update(ref fWorld, ref dummyRot, ref dummyScl, eye, !Input.IsMouseCapturedByUi))
            {
                gizmoUsed = true;
                Vector3 newCenter = HullWorldToLocal(part, fWorld);
                Vector3 delta = newCenter - oldCenter;
                var fVerts = cage.Faces[_sculptFaceIdx].Vertices;
                for (int i = 0; i < fVerts.Length; i++)
                {
                    var fv = cage.Vertices[fVerts[i]];
                    fv.Position += delta;
                    cage.Vertices[fVerts[i]] = fv;
                }
                cage.MarkDirty();
                cage.ComputeMassProperties(out float massKg, out _, out _, out _);
                part.MassKg = massKg;
                _uiDirty = true;
                return true;
            }
        }

        // 3. Click to select any control-cage Vertex (preferred within 16px) or Face (via raycast / centroid)!
        if (!gizmoUsed && !Gizmo.Dragging && !Input.IsMouseCapturedByUi && Input.IsMouseButtonPressed(MouseButton.Left))
        {
            float bestPx = 18f;
            int hitVert = -1;
            for (int v = 0; v < cage.Vertices.Count; v++)
            {
                if (EditorViewport.TryProject(HullLocalToWorld(part, cage.Vertices[v].Position), out var scr))
                {
                    float px = Vector2.Distance(scr, Input.MousePosition);
                    if (px < bestPx) { bestPx = px; hitVert = v; }
                }
            }
            if (hitVert >= 0)
            {
                _sculptVertexIdx = hitVert;
                _sculptFaceIdx = -1;
                Vector3 vp = cage.Vertices[hitVert].Position;
                SetStatus($"Sculpt Vertex #{hitVert} ({vp.X:0.##}, {vp.Y:0.##}, {vp.Z:0.##}) — drag 3D arrows to shape! (Symmetry={SymmetryLabel(_symmetry)})");
                return true;
            }

            int hitFace = TryPickHullFace(part, cage);
            if (hitFace >= 0 && hitFace < cage.Faces.Count)
            {
                _sculptFaceIdx = hitFace;
                _sculptVertexIdx = -1;
                var f = cage.Faces[hitFace];
                SetStatus($"Sculpt Face #{hitFace} [{f.Sector} | {f.Material} | {f.ThicknessMm:0}mm] — drag arrows to push/pull, P=Paint, O=Hatch/Glass, +/- Armor mm.");
                return true;
            }
        }
        return gizmoUsed;
    }

    private void DrawHullSculptOverlay(PlacedPart part, HullCage cage)
    {
        Vector4 wireCol = new(0.28f, 0.90f, 1.0f, 0.65f);
        Vector4 selFaceCol = new(1.0f, 0.88f, 0.20f, 0.98f);
        Vector4 vertIdleCol = new(1.0f, 0.68f, 0.18f, 0.92f);
        Vector4 faceDotCol = new(0.25f, 0.95f, 0.85f, 0.85f);

        // Draw every face edge of the control cage
        for (int fi = 0; fi < cage.Faces.Count; fi++)
        {
            var f = cage.Faces[fi];
            Vector4 col = fi == _sculptFaceIdx ? selFaceCol
                : f.Sector == HullSectorKind.Hatch ? new(1.0f, 0.45f, 0.20f, 0.9f)
                : f.Sector == HullSectorKind.Glass ? new(0.40f, 0.85f, 1.0f, 0.9f)
                : wireCol;
            float thick = fi == _sculptFaceIdx ? 2.8f : 1.4f;
            for (int k = 0; k < f.Vertices.Length; k++)
            {
                var a = HullLocalToWorld(part, cage.Vertices[f.Vertices[k]].Position);
                var b = HullLocalToWorld(part, cage.Vertices[f.Vertices[(k + 1) % f.Vertices.Length]].Position);
                _view.Pen.Line(a, b, col, thick);
            }
            var cW = HullLocalToWorld(part, FaceCentroid(cage, fi));
            _view.Pen.Point(cW, fi == _sculptFaceIdx ? selFaceCol : faceDotCol, fi == _sculptFaceIdx ? 10f : 5.5f);
        }

        // Draw clickable vertex handles
        for (int vi = 0; vi < cage.Vertices.Count; vi++)
        {
            var vW = HullLocalToWorld(part, cage.Vertices[vi].Position);
            _view.Pen.Point(vW, vi == _sculptVertexIdx ? SelectColor : vertIdleCol, vi == _sculptVertexIdx ? 12f : 7.5f);
        }

        // Draw active 3D Gizmo right on the selected vertex or face
        Vector3D<double> eye = _view.Camera.Get<TransformComponent>().Position;
        if (_sculptVertexIdx >= 0 && _sculptVertexIdx < cage.Vertices.Count)
            Gizmo.Draw(_view.Pen, HullLocalToWorld(part, cage.Vertices[_sculptVertexIdx].Position), part.Rotation, eye);
        else if (_sculptFaceIdx >= 0 && _sculptFaceIdx < cage.Faces.Count)
            Gizmo.Draw(_view.Pen, HullLocalToWorld(part, FaceCentroid(cage, _sculptFaceIdx)), part.Rotation, eye);
    }

    /// <summary>
    /// Exact surface raycast against a placed part: uses real triangulated exterior faces for <see cref="HullCageComponent"/>
    /// (so parts stick flush to sloped armor plates, rounded turrets, fuselages, and V-hulls!) with OBB fallback for other parts.
    /// </summary>
    private static bool RaycastPartSurface(
        PlacedPart part,
        CatalogPart spec,
        Vector3 rayOrigin,
        Vector3 rayDir,
        out float hitT,
        out Vector3 hitPoint,
        out Vector3 hitNormal)
    {
        hitT = float.MaxValue;
        hitPoint = Vector3.Zero;
        hitNormal = Vector3.UnitY;

        if (part.Live.IsAlive() && part.Live.Has<HullCageComponent>())
        {
            ref var hc = ref part.Live.Get<HullCageComponent>();
            var cage = CraftDesign.ResolveHull(ref hc);
            if (cage != null && cage.Faces.Count > 0)
            {
                Quaternion invRot = Quaternion.Inverse(part.Rotation);
                Vector3 invS = new(
                    MathF.Abs(part.Scale.X) > 1e-4f ? 1f / part.Scale.X : 1f,
                    MathF.Abs(part.Scale.Y) > 1e-4f ? 1f / part.Scale.Y : 1f,
                    MathF.Abs(part.Scale.Z) > 1e-4f ? 1f / part.Scale.Z : 1f);
                Vector3 localO = Vector3.Transform(rayOrigin - part.Position, invRot) * invS;
                Vector3 localDUnnorm = Vector3.Transform(rayDir, invRot) * invS;
                float dirScale = localDUnnorm.Length();
                if (dirScale > 1e-6f)
                {
                    Vector3 localD = localDUnnorm / dirScale;
                    var mesh = HullCageMesher.BuildMesh(cage);
                    float bestLocalT = float.MaxValue;
                    Vector3 bestLocalN = Vector3.UnitY;
                    bool hitAny = false;

                    void CheckTris(List<CraftMeshVertex> verts, List<uint> indices)
                    {
                        for (int i = 0; i + 2 < indices.Count; i += 3)
                        {
                            Vector3 v0 = verts[(int)indices[i]].Position;
                            Vector3 v1 = verts[(int)indices[i + 1]].Position;
                            Vector3 v2 = verts[(int)indices[i + 2]].Position;
                            if (RayIntersectsTriangle(localO, localD, v0, v1, v2, out float triT) && triT < bestLocalT)
                            {
                                Vector3 n = Vector3.Cross(v1 - v0, v2 - v0);
                                if (n.LengthSquared() < 1e-10f) continue;
                                n = Vector3.Normalize(n);
                                if (Vector3.Dot(n, localD) > 0f) n = -n;
                                bestLocalT = triT;
                                bestLocalN = n;
                                hitAny = true;
                            }
                        }
                    }

                    CheckTris(mesh.SolidVertices, mesh.SolidIndices);
                    CheckTris(mesh.GlassVertices, mesh.GlassIndices);
                    if (hitAny)
                    {
                        Vector3 localHit = localO + localD * bestLocalT;
                        hitPoint = part.Position + Vector3.Transform(localHit * part.Scale, part.Rotation);
                        hitT = Vector3.Dot(hitPoint - rayOrigin, rayDir);
                        if (hitT > 0.01f)
                        {
                            Vector3 scaledN = bestLocalN * invS;
                            hitNormal = scaledN.LengthSquared() > 1e-8f
                                ? Vector3.Normalize(Vector3.Transform(scaledN, part.Rotation))
                                : Vector3.UnitY;
                            return true;
                        }
                    }
                }
            }
        }

        Vector3 half = Vector3.Max(spec.VisualSize * part.UserScale * 0.5f, new Vector3(0.16f));
        Vector3 localCenter = spec.LocalCenter * part.UserScale;
        if (part.MirroredX) localCenter.X = -localCenter.X;
        Vector3 obbCenter = part.Position + Vector3.Transform(localCenter, part.Rotation);
        if (RayIntersectsObb(rayOrigin, rayDir, obbCenter, part.Rotation, half, out hitT, out hitNormal))
        {
            hitPoint = rayOrigin + rayDir * hitT;
            return true;
        }
        return false;
    }

    private static bool RayIntersectsTriangle(Vector3 orig, Vector3 dir, Vector3 v0, Vector3 v1, Vector3 v2, out float t)
    {
        t = 0f;
        Vector3 e1 = v1 - v0;
        Vector3 e2 = v2 - v0;
        Vector3 p = Vector3.Cross(dir, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-7f) return false;
        float invDet = 1f / det;
        Vector3 s = orig - v0;
        float u = Vector3.Dot(s, p) * invDet;
        if (u < 0f || u > 1f) return false;
        Vector3 q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(dir, q) * invDet;
        if (v < 0f || u + v > 1f) return false;
        float hit = Vector3.Dot(e2, q) * invDet;
        if (hit <= 0.001f) return false;
        t = hit;
        return true;
    }

    private void EditSelectedHullThickness(float deltaMeters)
    {
        if (!TryGetSelectedHull(out var part, out var cage)) { SetStatus("Place or select a Hull Cage part first."); return; }
        float deltaMm = deltaMeters * 1000f;
        int faceIdx = (_hullSculptMode && _sculptFaceIdx >= 0 && _sculptFaceIdx < cage.Faces.Count)
            ? _sculptFaceIdx
            : TryPickHullFace(part, cage);
        if (faceIdx >= 0 && faceIdx < cage.Faces.Count)
        {
            var f = cage.Faces[faceIdx];
            cage.SetFaceThickness(faceIdx, f.ThicknessMm + deltaMm);
            cage.ComputeMassProperties(out float massKg, out _, out _, out _);
            part.MassKg = massKg;
            _uiDirty = true;
            SetStatus($"Face #{faceIdx} armor thickness -> {f.ThicknessMm:0} mm (total mass {part.MassKg:0} kg).");
            return;
        }
        for (int i = 0; i < cage.Faces.Count; i++)
            if (cage.Faces[i].Sector == HullSectorKind.Solid)
                cage.SetFaceThickness(i, cage.Faces[i].ThicknessMm + deltaMm);
        cage.ComputeMassProperties(out float totalMassKg, out _, out _, out _);
        part.MassKg = totalMassKg;
        _uiDirty = true;
        float avgMm = cage.Faces.Where(f => f.Sector == HullSectorKind.Solid).Select(f => f.ThicknessMm).DefaultIfEmpty(35f).Average();
        SetStatus($"Adjusted all '{part.ProtoId}' armor plates -> avg {avgMm:0} mm (mass {part.MassKg:0} kg).");
    }

    private void CycleAndPaintSelectedHullMaterial()
    {
        if (!TryGetSelectedHull(out var part, out var cage)) { SetStatus("Place or select a Hull Cage part first."); return; }
        _paintMaterial = (HullMaterialKind)(((int)_paintMaterial + 1) % 6);
        int slot = Math.Clamp((int)_paintMaterial, 0, 5);
        int faceIdx = (_hullSculptMode && _sculptFaceIdx >= 0 && _sculptFaceIdx < cage.Faces.Count)
            ? _sculptFaceIdx
            : TryPickHullFace(part, cage);
        if (faceIdx >= 0 && faceIdx < cage.Faces.Count)
        {
            cage.PaintFace(faceIdx, slot, _paintMaterial);
            SetStatus($"Painted Face #{faceIdx} UV1 slot {slot} -> {_paintMaterial}.");
        }
        else
        {
            for (int i = 0; i < cage.Faces.Count; i++) cage.PaintFace(i, slot, _paintMaterial);
            SetStatus($"Painted '{part.ProtoId}' UV1 slot {slot} -> {_paintMaterial} (select a face in Sculpt [H] or point at a plate and press P).");
        }
        cage.ComputeMassProperties(out float massKg, out _, out _, out _);
        part.MassKg = massKg;
        _uiDirty = true;
    }

    private void CycleSelectedHullFaceSector()
    {
        if (!TryGetSelectedHull(out var part, out var cage)) { SetStatus("Place or select a Hull Cage part first."); return; }
        int faceIdx = (_hullSculptMode && _sculptFaceIdx >= 0 && _sculptFaceIdx < cage.Faces.Count)
            ? _sculptFaceIdx
            : TryPickHullFace(part, cage);
        if (faceIdx < 0 || faceIdx >= cage.Faces.Count)
        {
            SetStatus("Enter Sculpt Mode (H) and click a face, or point cursor at a hull plate face and press O to cycle Solid / Glass / Hatch / Open / TurretRing / Mantlet.");
            return;
        }
        var next = (HullSectorKind)(((int)cage.Faces[faceIdx].Sector + 1) % 6);
        cage.SetFaceSector(faceIdx, next);
        cage.ComputeMassProperties(out float massKg, out _, out _, out _);
        part.MassKg = massKg;
        _uiDirty = true;
        SetStatus($"Face #{faceIdx} sector -> {next} (hollow interior & refractive glass/hatch updated live).");
    }

    private void CycleSelectedHullDetailScale()
    {
        if (!TryGetSelectedHull(out _, out var cage)) { SetStatus("Place or select a Hull Cage part first."); return; }
        float cur = cage.Faces.Count > 0 && cage.Faces[0].DetailTileMetres > 0f ? cage.Faces[0].DetailTileMetres : 1.0f;
        float next = cur < 0.75f ? 1.0f : cur < 1.5f ? 2.0f : 0.5f;
        for (int i = 0; i < cage.Faces.Count; i++) cage.Faces[i].DetailTileMetres = next;
        cage.MarkDirty();
        _uiDirty = true;
        SetStatus($"Metric UV2 detail tile scale -> {next:0.0} m/tile (uniform world-scale, zero UV stretch).");
    }

    private string ReadLiveCraftName()
    {
        string raw = _craftNameInput.IsAlive() && _craftNameInput.Has<WidgetTextComponent>()
            ? _craftNameInput.Get<WidgetTextComponent>().Text ?? string.Empty
            : _designName;
        string clean = SanitizeCraftName(raw);
        if (clean.Length == 0) clean = "CustomCraft";
        _designName = clean;
        return clean;
    }

    private static string SanitizeCraftName(string raw)
    {
        var sb = new StringBuilder(raw.Length);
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
        var inv = CultureInfo.InvariantCulture;
        if (parts.Length == 1 && float.TryParse(parts[0], NumberStyles.Float, inv, out float u) && u > 0f)
        {
            scale = new Vector3(u);
            return true;
        }
        if (parts.Length >= 3
            && float.TryParse(parts[0], NumberStyles.Float, inv, out float sx) && sx > 0f
            && float.TryParse(parts[1], NumberStyles.Float, inv, out float sy) && sy > 0f
            && float.TryParse(parts[2], NumberStyles.Float, inv, out float sz) && sz > 0f)
        {
            scale = new Vector3(sx, sy, sz);
            return true;
        }
        return false;
    }

    private static string FormatScale(Vector3 s) =>
        MathF.Abs(s.X - s.Y) < 0.01f && MathF.Abs(s.Y - s.Z) < 0.01f
            ? $"{s.X:0.##}"
            : $"{s.X:0.##},{s.Y:0.##},{s.Z:0.##}";

    private void SetStatus(string text)
    {
        _statusText = text;
        _uiDirty = true;
        LogInfo(text);
    }

    private static void SetText(Entity w, string text)
    {
        if (w.IsAlive() && w.Has<WidgetTextComponent>()) w.Get<WidgetTextComponent>().Text = text;
    }

    private static int SymmetryCount(SymmetryMode m) => m switch
    {
        SymmetryMode.Mirror2 => 2,
        SymmetryMode.Radial3 => 3,
        SymmetryMode.Radial4 => 4,
        SymmetryMode.Radial6 => 6,
        _ => 1
    };

    private static string SymmetryLabel(SymmetryMode m) => m switch
    {
        SymmetryMode.Mirror2 => "2x Mirror",
        SymmetryMode.Radial3 => "3x Radial",
        SymmetryMode.Radial4 => "4x Radial",
        SymmetryMode.Radial6 => "6x Radial",
        _ => "1x Single"
    };

    private static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        if (from.LengthSquared() < 1e-6f || to.LengthSquared() < 1e-6f) return Quaternion.Identity;
        Vector3 f = Vector3.Normalize(from);
        Vector3 t = Vector3.Normalize(to);
        float dot = Vector3.Dot(f, t);
        if (dot > 0.9999f) return Quaternion.Identity;
        if (dot < -0.9999f) return Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI);
        Vector3 axis = Vector3.Cross(f, t);
        return Quaternion.Normalize(new Quaternion(axis.X, axis.Y, axis.Z, 1f + dot));
    }

    private static bool RayIntersectsObb(
        Vector3 rayOrigin,
        Vector3 rayDir,
        Vector3 boxCenter,
        Quaternion boxRot,
        Vector3 halfExtents,
        out float hitT,
        out Vector3 hitNormal)
    {
        hitT = 0f;
        hitNormal = Vector3.UnitY;

        Quaternion invRot = Quaternion.Inverse(boxRot);
        Vector3 localO = Vector3.Transform(rayOrigin - boxCenter, invRot);
        Vector3 localD = Vector3.Transform(rayDir, invRot);

        float tMin = 0.01f;
        float tMax = float.MaxValue;
        Vector3 localN = Vector3.UnitY;

        for (int axis = 0; axis < 3; axis++)
        {
            float o = axis == 0 ? localO.X : axis == 1 ? localO.Y : localO.Z;
            float d = axis == 0 ? localD.X : axis == 1 ? localD.Y : localD.Z;
            float h = axis == 0 ? halfExtents.X : axis == 1 ? halfExtents.Y : halfExtents.Z;

            if (MathF.Abs(d) < 1e-6f)
            {
                if (o < -h || o > h) return false;
                continue;
            }

            float invD = 1f / d;
            float t1 = (-h - o) * invD;
            float t2 = ( h - o) * invD;
            float sign = -1f;
            if (t1 > t2)
            {
                (t1, t2) = (t2, t1);
                sign = 1f;
            }

            if (t1 > tMin)
            {
                tMin = t1;
                localN = axis == 0 ? new Vector3(sign, 0, 0) : axis == 1 ? new Vector3(0, sign, 0) : new Vector3(0, 0, sign);
            }
            if (t2 < tMax) tMax = t2;
            if (tMin > tMax) return false;
        }

        hitT = tMin;
        hitNormal = Vector3.Normalize(Vector3.Transform(localN, boxRot));
        return true;
    }
}
