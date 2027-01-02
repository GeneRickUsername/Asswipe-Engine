using System.ComponentModel;

namespace Asswipe.Shared.Prototypes.Maps;

public enum HouseSide : byte { Front, Back, Right, Left }
public enum HouseOpeningKind : byte { Window, Door }

/// <summary>How a door or window ends at the top.</summary>
public enum HouseTop : byte
{
    Square,
    /// <summary>Square, with a keystone over it.</summary>
    Keystone,
    /// <summary>A real arch: the hole, the door leaf and the glass are all round.</summary>
    Round
}

/// <summary>Beams on the outside of a floor.</summary>
public enum HouseTimber : byte { Framed, Corners, None }
public enum HouseRoofKind : byte { Gable, Hip }
public enum HousePartKind : byte { Porch, Bay, Sign, Turret, Chimney }

/// <summary>
/// How a house is built, in meters and degrees. The house faces +Z: "along" a wall is measured from its middle, to the right as seen from
/// outside. Made into a mesh by <c>SettlementMeshBuilder.BuildHouse</c>, edited in the Map Editor.
/// </summary>
public sealed class HouseDesign
{
    /// <summary>How much wider than the ground floor the stone base is.</summary>
    [DefaultValue(0.28f)] public float Plinth { get; set; } = 0.28f;
    /// <summary>From the ground up.</summary>
    public List<HouseFloor> Floors { get; set; } = new();
    public List<HouseOpening> Openings { get; set; } = new();
    public HouseRoof Roof { get; set; } = new();
    public List<HousePart> Parts { get; set; } = new();
    public HouseShape Shape { get; set; } = new();
    /// <summary>A wall colour of <c>HousePalette</c>. Empty: every house of a town gets its own.</summary>
    [DefaultValue("")] public string Walls { get; set; } = string.Empty;
    /// <summary>A roof colour of <c>HousePalette</c>. Empty: every house of a town gets its own.</summary>
    [DefaultValue("")] public string Tiles { get; set; } = string.Empty;
}

public sealed class HouseFloor
{
    [DefaultValue(6f)] public float Width { get; set; } = 6f;
    [DefaultValue(6f)] public float Depth { get; set; } = 6f;
    [DefaultValue(3f)] public float Height { get; set; } = 3f;
    /// <summary>How far its floorboards lie over the walls of the floor below.</summary>
    [DefaultValue(0.08f)] public float Lift { get; set; } = 0.08f;
    [DefaultValue(HouseTimber.Framed)] public HouseTimber Timber { get; set; } = HouseTimber.Framed;
    /// <summary>Carved brackets under what stands on this floor: how many in front and behind, and on each side.</summary>
    [DefaultValue(0)] public int Brackets { get; set; }
    [DefaultValue(0)] public int SideBrackets { get; set; }
    /// <summary>The stairs up from this floor, toward the street. The highest floor has none.</summary>
    public HouseStairs? Stairs { get; set; }
}

public sealed class HouseStairs
{
    [DefaultValue(0f)] public float X { get; set; }
    /// <summary>Where the first step begins.</summary>
    [DefaultValue(0f)] public float Z { get; set; }
    [DefaultValue(1.15f)] public float Width { get; set; } = 1.15f;
    [DefaultValue(4.2f)] public float Run { get; set; } = 4.2f;
}

public sealed class HouseOpening
{
    [DefaultValue(0)] public int Floor { get; set; }
    [DefaultValue(HouseSide.Front)] public HouseSide Side { get; set; }
    [DefaultValue(HouseOpeningKind.Window)] public HouseOpeningKind Kind { get; set; }
    [DefaultValue(0f)] public float Along { get; set; }
    /// <summary>How high over the floor it begins. Doors begin at the floor.</summary>
    [DefaultValue(0f)] public float Sill { get; set; }
    [DefaultValue(1.35f)] public float Width { get; set; } = 1.35f;
    [DefaultValue(1.45f)] public float Height { get; set; } = 1.45f;
    [DefaultValue(HouseTop.Square)] public HouseTop Top { get; set; }
    [DefaultValue(false)] public bool Shutters { get; set; }
}

public sealed class HouseRoof
{
    [DefaultValue(HouseRoofKind.Gable)] public HouseRoofKind Kind { get; set; }
    [DefaultValue(2.8f)] public float Height { get; set; } = 2.8f;
    [DefaultValue(0.5f)] public float Overhang { get; set; } = 0.5f;
    /// <summary>How far over the highest walls the tiles begin.</summary>
    [DefaultValue(0.22f)] public float Lift { get; set; } = 0.22f;
    /// <summary>The moulding under the eaves: from where over the highest walls, how high, and how much wider than they are.</summary>
    [DefaultValue(-0.02f)] public float MouldingLift { get; set; } = -0.02f;
    [DefaultValue(0.28f)] public float MouldingHeight { get; set; } = 0.28f;
    [DefaultValue(0.42f)] public float MouldingOver { get; set; } = 0.42f;
    public List<HouseDormer> Dormers { get; set; } = new();
}

/// <summary>A window in the front of the roof.</summary>
public sealed class HouseDormer
{
    [DefaultValue(0f)] public float Along { get; set; }
    [DefaultValue(1.6f)] public float Width { get; set; } = 1.6f;
}

/// <summary>Something built onto a house. Porches and bays are in front, a turret is on the front right corner of an upper floor.</summary>
public sealed class HousePart
{
    [DefaultValue(HousePartKind.Porch)] public HousePartKind Kind { get; set; }
    [DefaultValue(0)] public int Floor { get; set; }
    /// <summary>The wall a sign hangs on.</summary>
    [DefaultValue(HouseSide.Front)] public HouseSide Side { get; set; }
    /// <summary>Along the wall. For a chimney: to the right of the middle of the house.</summary>
    [DefaultValue(0f)] public float Along { get; set; }
    /// <summary>Of a chimney only: toward the street from the middle of the house.</summary>
    [DefaultValue(0f)] public float Forward { get; set; }
    /// <summary>Over its floor. For a chimney: over the highest walls.</summary>
    [DefaultValue(0f)] public float Up { get; set; }
    [DefaultValue(0f)] public float Width { get; set; }
    [DefaultValue(0f)] public float Height { get; set; }
    /// <summary>How far it sticks out. For a turret: the radius of its roof.</summary>
    [DefaultValue(0f)] public float Out { get; set; }
    /// <summary>Of a turret only: how high its pointed roof is.</summary>
    [DefaultValue(0f)] public float Peak { get; set; }
    /// <summary>Of a turret only: its windows.</summary>
    [DefaultValue(HouseTop.Square)] public HouseTop Top { get; set; }
}

/// <summary>How crooked a house is. Floors and stairs stay level, whatever the walls do.</summary>
public sealed class HouseShape
{
    /// <summary>How much further out the walls stand at the ground, on every side.</summary>
    [DefaultValue(0f)] public float Flare { get; set; }
    /// <summary>Degrees to the right, and toward the street.</summary>
    [DefaultValue(0f)] public float LeanRight { get; set; }
    [DefaultValue(0f)] public float LeanForward { get; set; }
    /// <summary>How far the walls belly out halfway up.</summary>
    [DefaultValue(0f)] public float Bulge { get; set; }
    /// <summary>Degrees from the ground to the eaves.</summary>
    [DefaultValue(0f)] public float Twist { get; set; }
    /// <summary>How far walls and corners wander off on their own.</summary>
    [DefaultValue(0f)] public float Wobble { get; set; }
    /// <summary>How far the middle of the ridge hangs down.</summary>
    [DefaultValue(0f)] public float Sag { get; set; }
    /// <summary>How far the edges of the roof curl up.</summary>
    [DefaultValue(0f)] public float Curl { get; set; }
    /// <summary>In how many versions the house stands in a town, each crooked in its own way.</summary>
    [DefaultValue(1)] public int Versions { get; set; } = 1;
    [DefaultValue(0)] public int Seed { get; set; }

    [YamlDotNet.Serialization.YamlIgnore]
    public bool Straight => Flare == 0f && LeanRight == 0f && LeanForward == 0f && Bulge == 0f && Twist == 0f && Wobble == 0f && Sag == 0f && Curl == 0f;
}
