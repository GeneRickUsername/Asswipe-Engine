using System.Numerics;
using Asswipe.Client.Graphics.Foliage.Plants;
using Asswipe.Client.Systems.Editor;
using Asswipe.Shared.Editor;
using Asswipe.Shared.Nature;
using Asswipe.Shared.Prototypes.Nature;
using Xunit;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Asswipe.Shared.YAML.TypeConverter;

namespace Asswipe.IntegrationTests;

/// <summary>How plants grow from their designs, without the game.</summary>
public sealed class PlantTests
{
    public static readonly TheoryData<PlantKind> Kinds = [.. Enum.GetValues<PlantKind>()];

    private static PlantDesignPrototype Design(PlantKind kind) => new()
    {
        ID = "Test", Kind = kind, Seed = 7, Height = 4f, Stems = 4, Roots = 5, Branches = 4, HangingVines = 3, WrappingVines = 1, Blooms = 3, Leaves = 8
    };

    private static List<PlantVertex> All(GrownPlant plant) => [.. plant.Meshes.SelectMany(m => m.Vertices)];

    [Theory, MemberData(nameof(Kinds))]
    public void TheSameDesignGrowsTheSamePlant(PlantKind kind)
    {
        var design = Design(kind);
        var first = All(PlantGrower.Grow(design));
        Assert.Equal(first, All(PlantGrower.Grow(StateCopy.Of(design))));
        design.Seed++;
        Assert.NotEqual(first, All(PlantGrower.Grow(design)));
    }

    /// <summary>Every slider at both of its ends still makes a plant that can be drawn.</summary>
    [Theory, MemberData(nameof(Kinds))]
    public void EverySliderEndGrows(PlantKind kind)
    {
        foreach (var slider in PlantSlider.Of(kind))
            foreach (float value in new[] { slider.Min, slider.Max })
            {
                var design = Design(kind);
                slider.Set(design, value);
                Assert.Equal(value, slider.Get(design), 0.01f);
                var plant = PlantGrower.Grow(design);
                foreach (var mesh in plant.Meshes)
                {
                    Assert.All(mesh.Vertices, v => Assert.True(float.IsFinite(v.Position.LengthSquared()) && MathF.Abs(v.Normal.Length() - 1f) < 0.01f, $"{slider.Id} {value}: {v}"));
                    Assert.True(mesh.Indices.Count % 3 == 0 && mesh.Indices.All(i => i < mesh.Vertices.Count), slider.Id);
                }
                Assert.InRange(plant.Triangles, 1, 400_000);
            }
    }

    [Theory, MemberData(nameof(Kinds))]
    public void ChangingTheLeavesLeavesTheStemsAlone(PlantKind kind)
    {
        var design = Design(kind);
        var stems = PlantGrower.Grow(design).Stems.Vertices;
        (design.LeafLength, design.Leaves, design.Droop) = (1f, 12, 90f);
        Assert.Equal(stems, PlantGrower.Grow(design).Stems.Vertices);
    }

    /// <summary>A cactus has round tops, and its arms turn up instead of sticking out.</summary>
    [Fact]
    public void ACactusIsAsTallAsItSaysAndItsArmsStandUp()
    {
        var design = new PlantDesignPrototype { Kind = PlantKind.Cactus, Seed = 3, Height = 5f, Crook = 0f, Bend = 0f, StemRadius = 0.25f, BranchStart = 0.4f, BranchLength = 1.5f };
        var bare = PlantGrower.Grow(design);
        design.Branches = 4;
        var armed = PlantGrower.Grow(design);
        Assert.Equal((1, 5, 0), (bare.StemCount, armed.StemCount, armed.LeafCount));
        Assert.InRange(bare.Bounds().High.Y, 4.4f, 5.6f);
        Assert.InRange(bare.Bounds().High.X, 0.2f, 0.3f);
        // No arm reaches further than its elbow and its own thickness.
        Assert.InRange(armed.Bounds().High.X, 0.4f, 1.1f);
        Assert.Equal(FoliageColliderKind.TrunkCapsule, PlantFiles.Species(design, null, armed).ColliderKind);
        design.Height = 0.6f;
        Assert.Equal(FoliageColliderKind.None, PlantFiles.Species(design, null).ColliderKind);
    }

    /// <summary>Stems are drawn from one side only, so their triangles have to face out.</summary>
    [Fact]
    public void StemsFaceOut()
    {
        var mesh = new PlantMesh();
        mesh.Tube([Vector3.Zero, Vector3.UnitY, new Vector3(0.5f, 2f, 0f)], [0.2f, 0.2f, 0.1f], 8, 1f, _ => 0f);
        mesh.Ball(Vector3.UnitX * 3f, 0.5f, 0f);
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var (a, b, c) = (mesh.Vertices[(int)mesh.Indices[i]], mesh.Vertices[(int)mesh.Indices[i + 1]], mesh.Vertices[(int)mesh.Indices[i + 2]]);
            var n = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (n.Length() > 1e-6f) Assert.True(Vector3.Dot(n, a.Normal + b.Normal + c.Normal) > 0f, $"triangle {i / 3}");
        }
    }

    [Fact]
    public void AModelOfAnySizeBecomesALeaf()
    {
        var piece = PlantPiece.Fit([new(-3f, 1f, 0f), new(5f, 1f, 0f), new(1f, 21f, 2f)], [0, 1, 2])!;
        Assert.Equal([new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f), new Vector3(0f, 1f, 0.25f)], piece.Points);
        Assert.Null(PlantPiece.Fit([Vector3.Zero, Vector3.UnitY, Vector3.UnitY * 2f], [0, 1, 2]));
    }

    [Fact]
    public void EveryPaintedShapeHasAnOutline()
    {
        foreach (string shape in PlantPiece.LeafShapes)
        {
            var image = PlantPainter.Leaf(shape, new Vector3(0.1f, 0.3f, 0.1f), new Vector3(0.5f, 0.7f, 0.2f));
            int covered = 0;
            for (int i = 3; i < image.Data.Length; i += 4) covered += image.Data[i] > 127 ? 1 : 0;
            Assert.InRange(covered / (float)(image.Width * image.Height), 0.2f, 0.9f);
        }
    }

    [Fact]
    public void ADesignIsReadAsItWasWritten()
    {
        var design = Design(PlantKind.Tree);
        (design.Roots, design.Bend, design.LeafColor) = (0, 0f, new Vector3(0.125f, 0.5f, 0.25f));
        var reader = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).WithTypeConverter(new Vector3YamlConverter()).Build();
        Assert.True(StateCopy.Same(design, reader.Deserialize<PlantDesignPrototype>(PlantFiles.Text(design))));
    }

    [Fact]
    public void ColoursGoThereAndBack()
    {
        foreach (var color in new Vector3[] { new(0.1f, 0.3f, 0.1f), new(0.62f, 0.16f, 0.68f), new(0.9f, 0.7f, 0.2f), new(0.2f, 0.4f, 0.9f), new(0.5f, 0.5f, 0.5f), Vector3.Zero })
            Assert.True(Vector3.Distance(color, PlantColor.FromHsv(PlantColor.ToHsv(color, default))) < 1e-4f, $"{color}");
    }

    [Fact]
    public void ExtremeTreeAndYamlSerializationStayBoundedAndClean()
    {
        var extreme = new PlantDesignPrototype
        {
            ID = "MaxTree", Kind = PlantKind.Tree, Seed = 9, Height = 20f, Crook = 1f,
            Branches = 14, Splits = 3, Leaves = 40, HangingVines = 12, WrappingVines = 4, Blooms = 12
        };
        var leaf = PlantPiece.Plain;
        var grown = PlantGrower.Grow(extreme, leaf);
        Assert.InRange(grown.LeafCount, 1, 1600);
        Assert.InRange(grown.Triangles, 1, 200_000);
        foreach (var mesh in grown.Meshes)
            Assert.All(mesh.Vertices, v => Assert.True(float.IsFinite(v.Position.LengthSquared()) && MathF.Abs(v.Normal.Length() - 1f) < 0.01f));

        var species = PlantFiles.Species(extreme, null, grown);
        string yaml = PlantFiles.Write(extreme, species);
        Assert.DoesNotContain("effectiveStratum", yaml);
        Assert.DoesNotContain("effectiveCrownRadius", yaml);
        Assert.True(species.CrownRadius > 0.5f);
        Assert.True(species.CastShadows);

        var bush = PlantFiles.Species(Design(PlantKind.Bush), null);
        Assert.False(bush.CastShadows);

        // Verify AW2 tight silhouette leaf hulls trim transparent corner area vs rectangular strip while keeping valid UVs
        static float StripArea(PlantPiece p)
        {
            float sum = 0f;
            for (int i = 0; i + 2 < p.Triangles.Length; i += 3)
                sum += Vector3.Cross(p.Points[p.Triangles[i + 1]] - p.Points[p.Triangles[i]], p.Points[p.Triangles[i + 2]] - p.Points[p.Triangles[i]]).Length() * 0.5f;
            return sum;
        }
        float rectArea = StripArea(PlantPiece.Plain);
        Assert.True(StripArea(PlantPiece.ForShape("Oval", true)) < rectArea * 0.90f);
        Assert.True(StripArea(PlantPiece.ForShape("Petal", false)) < StripArea(PlantPiece.Small) * 0.90f);

        // Verify hierarchical GPU bone-wind pivots are populated on grown branches & hanging vines
        Assert.Contains(grown.Stems.Vertices, v => v.Pivot.W > 0.05f);
        Assert.Contains(grown.Vines.Vertices, v => v.Pivot.W > 0.25f);
    }
}
