using System.Globalization;
using Asswipe.Shared.Prototypes.Nature;

namespace Asswipe.Client.Systems.Editor;

/// <summary>A number of a plant that the Plant Editor shows as a slider. Lengths are in centimetres unless <paramref name="Unit"/> says metres.</summary>
/// <param name="Kinds">The plants that have it. Empty: all.</param>
public sealed record PlantSlider(string Id, string Label, string Unit, float Min, float Max, float Step, Func<PlantDesignPrototype, float> Get, Action<PlantDesignPrototype, float> Set, params PlantKind[] Kinds)
{
    private const PlantKind Palm = PlantKind.Palm, Tree = PlantKind.Tree, Vine = PlantKind.Vine, Bush = PlantKind.Bush, Flower = PlantKind.Flower, Cactus = PlantKind.Cactus;
    private const float Cm = 100f;

    public static readonly PlantSlider[] All =
    [
        new("height", "Trunk height", "m", 2f, 24f, 0.1f, d => d.Height, (d, v) => d.Height = v, Palm, Tree),
        new("length", "Height", "m", 0.1f, 6f, 0.05f, d => d.Height, (d, v) => d.Height = v, Vine, Bush, Flower),
        new("columnheight", "Height", "m", 0.2f, 12f, 0.1f, d => d.Height, (d, v) => d.Height = v, Cactus),
        new("bend", "Bend", "%", 0f, 60f, 1f, d => d.Bend * 100f, (d, v) => d.Bend = v / 100f, Palm, Tree, Bush, Flower, Cactus),
        new("crook", "Crookedness", "%", 0f, 100f, 1f, d => d.Crook * 100f, (d, v) => d.Crook = v / 100f),
        new("trunk", "Trunk thickness", "cm", 10f, 240f, 1f, d => d.StemRadius * 2f * Cm, (d, v) => d.StemRadius = v / (2f * Cm), Palm, Tree, Cactus),
        new("stem", "Stem thickness", "cm", 0.4f, 16f, 0.1f, d => d.StemRadius * 2f * Cm, (d, v) => d.StemRadius = v / (2f * Cm), Vine, Bush, Flower),
        new("stems", "Stems", "", 1f, 24f, 1f, d => d.Stems, (d, v) => d.Stems = (int)v, Vine, Bush, Flower, Cactus),
        new("spread", "Spread", "deg", 0f, 90f, 1f, d => d.Spread, (d, v) => d.Spread = v, Vine, Bush, Flower, Cactus),
        new("ribs", "Ribs", "", 5f, 30f, 1f, d => d.Ribs, (d, v) => d.Ribs = (int)v, Cactus),
        new("arms", "Arms", "", 0f, 8f, 1f, d => d.Branches, (d, v) => d.Branches = (int)v, Cactus),
        new("armlength", "Arm length", "m", 0.2f, 5f, 0.1f, d => d.BranchLength, (d, v) => d.BranchLength = v, Cactus),
        new("roots", "Roots", "", 0f, 14f, 1f, d => d.Roots, (d, v) => d.Roots = (int)v, Palm, Tree),
        new("rootreach", "Root reach", "x", 1f, 8f, 0.1f, d => d.RootReach, (d, v) => d.RootReach = v, Palm, Tree),
        new("branches", "Branches", "", 0f, 14f, 1f, d => d.Branches, (d, v) => d.Branches = (int)v, Tree),
        new("splits", "Branch splits", "", 0f, 3f, 1f, d => d.Splits, (d, v) => d.Splits = (int)v, Tree),
        new("branchlength", "Branch length", "m", 0.3f, 8f, 0.1f, d => d.BranchLength, (d, v) => d.BranchLength = v, Tree),
        new("branchangle", "Branch angle", "deg", 5f, 110f, 1f, d => d.BranchAngle, (d, v) => d.BranchAngle = v, Tree),
        new("branchstart", "Branches start", "%", 20f, 85f, 1f, d => d.BranchStart * 100f, (d, v) => d.BranchStart = v / 100f, Tree, Cactus),
        new("curl", "Curl", "turns", 0f, 3f, 0.05f, d => d.Curl, (d, v) => d.Curl = v, Vine),
        new("leaves", "Leaves", "", 0f, 40f, 1f, d => d.Leaves, (d, v) => d.Leaves = (int)v, Palm, Tree, Vine, Bush, Flower),
        new("leaflength", "Leaf length", "cm", 20f, 450f, 5f, d => d.LeafLength * Cm, (d, v) => d.LeafLength = v / Cm, Palm, Tree),
        new("leafwidth", "Leaf width", "cm", 5f, 250f, 5f, d => d.LeafWidth * Cm, (d, v) => d.LeafWidth = v / Cm, Palm, Tree),
        new("smallleaflength", "Leaf length", "cm", 3f, 120f, 1f, d => d.LeafLength * Cm, (d, v) => d.LeafLength = v / Cm, Vine, Bush, Flower),
        new("smallleafwidth", "Leaf width", "cm", 2f, 80f, 1f, d => d.LeafWidth * Cm, (d, v) => d.LeafWidth = v / Cm, Vine, Bush, Flower),
        new("droop", "Leaf droop", "deg", -60f, 170f, 1f, d => d.Droop, (d, v) => d.Droop = v, Palm, Tree, Vine, Bush, Flower),
        new("fold", "Leaf fold", "%", 0f, 60f, 1f, d => d.Fold * 100f, (d, v) => d.Fold = v / 100f, Palm, Tree, Vine, Bush, Flower),
        new("hanging", "Hanging vines", "", 0f, 24f, 1f, d => d.HangingVines, (d, v) => d.HangingVines = (int)v, Palm, Tree),
        new("wrapping", "Wrapping vines", "", 0f, 6f, 1f, d => d.WrappingVines, (d, v) => d.WrappingVines = (int)v, Palm, Tree),
        new("blooms", "Flowers", "", 0f, 24f, 1f, d => d.Blooms, (d, v) => d.Blooms = (int)v),
        new("bloomsize", "Flower size", "cm", 2f, 90f, 1f, d => d.BloomSize * Cm, (d, v) => d.BloomSize = v / Cm),
        new("petals", "Petals", "", 3f, 20f, 1f, d => d.Petals, (d, v) => d.Petals = (int)v),
        new("petalwidth", "Petal width", "%", 10f, 120f, 1f, d => d.PetalWidth * 100f, (d, v) => d.PetalWidth = v / 100f),
        new("coresize", "Flower middle", "%", 2f, 120f, 1f, d => d.CoreSize * 100f, (d, v) => d.CoreSize = v / 100f),
        new("open", "Flower opens", "deg", 0f, 110f, 1f, d => d.Open, (d, v) => d.Open = v),
    ];

    public static IEnumerable<PlantSlider> Of(PlantKind kind) => All.Where(s => s.Kinds.Length == 0 || s.Kinds.Contains(kind));

    public string Show(PlantDesignPrototype design) => $"{Get(design).ToString("0.##", CultureInfo.InvariantCulture)} {Unit}".TrimEnd();
}
