using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Nature;

/// <summary>How a plant grows.</summary>
public enum PlantKind : byte
{
    /// <summary>One trunk with a ring of fronds on top.</summary>
    Palm,
    /// <summary>A trunk on roots that splits into branches with leaves at their ends.</summary>
    Tree,
    /// <summary>Long stems that wander up and curl at the end.</summary>
    Vine,
    /// <summary>Many short stems from one spot, covered in leaves.</summary>
    Bush,
    /// <summary>Thin stems with a bloom on each.</summary>
    Flower,
    /// <summary>Thick ribbed columns with round tops and arms that turn up.</summary>
    Cactus
}

/// <summary>What the skin of a stem looks like.</summary>
public enum PlantBark : byte
{
    Smooth,
    Furrows,
    Rings,
    /// <summary>Green skin with tufts of spines along the ribs.</summary>
    Spines
}

/// <summary>
/// A plant as the Plant Editor makes it: stems that are grown, and leaves and petals that are stuck onto them.
/// <see cref="Asswipe.Shared.Nature.PlantGrower"/> grows the same plant from it every time. A <see cref="FoliageSpeciesPrototype"/>
/// names it as its <see cref="FoliageSpeciesPrototype.Plant"/> to have it scattered over planets.
/// Lengths are in metres, angles in degrees and colours in sRGB.
/// </summary>
public sealed class PlantDesignPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    public PlantKind Kind { get; set; }
    /// <summary>The Plant Editor starts a new plant of this kind with it.</summary>
    public bool Starter { get; set; }
    /// <summary>Another number is another plant of the same design.</summary>
    public int Seed { get; set; } = 1;

    public float Height { get; set; } = 6f;
    /// <summary>How far the top leans over, as a share of the height.</summary>
    public float Bend { get; set; } = 0.1f;
    /// <summary>How crooked the stems are.</summary>
    public float Crook { get; set; } = 0.2f;

    /// <summary>How many stems come out of the ground (not of a palm or a tree).</summary>
    public int Stems { get; set; } = 1;
    public float StemRadius { get; set; } = 0.2f;
    /// <summary>How far stems lean away from each other.</summary>
    public float Spread { get; set; } = 35f;
    public PlantBark Bark { get; set; } = PlantBark.Furrows;
    public Vector3 StemColor { get; set; } = new(0.42f, 0.28f, 0.15f);

    /// <summary>How many ribs run up a cactus.</summary>
    public int Ribs { get; set; } = 14;

    public int Roots { get; set; }
    /// <summary>How far roots reach, in radii of the trunk.</summary>
    public float RootReach { get; set; } = 3.5f;

    public int Branches { get; set; }
    /// <summary>How often a branch splits again.</summary>
    public int Splits { get; set; } = 1;
    public float BranchLength { get; set; } = 2f;
    /// <summary>0 is straight up, 90 is level.</summary>
    public float BranchAngle { get; set; } = 50f;
    /// <summary>How far up the trunk the lowest branch is, as a share of the height.</summary>
    public float BranchStart { get; set; } = 0.6f;

    /// <summary>A shape of <see cref="Asswipe.Shared.Nature.PlantPiece.LeafShapes"/>, or the name of a model in <c>Assets/Models/Nature/Parts</c>.</summary>
    public string Leaf { get; set; } = "Oval";
    /// <summary>For each crown, branch end or stem.</summary>
    public int Leaves { get; set; } = 10;
    public float LeafLength { get; set; } = 0.5f;
    public float LeafWidth { get; set; } = 0.25f;
    /// <summary>How far a leaf bends down from its foot to its tip.</summary>
    public float Droop { get; set; } = 40f;
    /// <summary>How far the two halves of a leaf fold up.</summary>
    public float Fold { get; set; } = 0.2f;
    public Vector3 LeafColor { get; set; } = new(0.16f, 0.42f, 0.14f);
    public Vector3 LeafTipColor { get; set; } = new(0.50f, 0.70f, 0.22f);

    /// <summary>How many whole turns the end of a vine curls.</summary>
    public float Curl { get; set; } = 1.5f;
    /// <summary>Vines that hang from the branches of a tree or the crown of a palm.</summary>
    public int HangingVines { get; set; }
    /// <summary>Vines that wind up the trunk.</summary>
    public int WrappingVines { get; set; }
    public Vector3 VineColor { get; set; } = new(0.20f, 0.42f, 0.16f);

    public int Blooms { get; set; }
    public float BloomSize { get; set; } = 0.25f;
    /// <summary>As <see cref="Leaf"/>.</summary>
    public string Petal { get; set; } = "Petal";
    public int Petals { get; set; } = 6;
    public float PetalWidth { get; set; } = 0.5f;
    /// <summary>0 is a bud, 90 is flat.</summary>
    public float Open { get; set; } = 45f;
    /// <summary>How wide the ball in the middle of a bloom is, as a share of the length of its petals.</summary>
    public float CoreSize { get; set; } = 0.26f;
    public Vector3 PetalColor { get; set; } = new(0.25f, 0.06f, 0.36f);
    public Vector3 PetalTipColor { get; set; } = new(0.62f, 0.16f, 0.68f);
    public Vector3 CoreColor { get; set; } = new(0.92f, 0.72f, 0.18f);
}
