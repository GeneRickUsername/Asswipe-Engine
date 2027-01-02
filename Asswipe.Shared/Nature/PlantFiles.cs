using System.Numerics;
using Asswipe.Shared.Editor;
using Asswipe.Shared.Prototypes.Nature;
using Asswipe.Shared.YAML;
using Asswipe.Shared.YAML.TypeConverter;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Shared.Nature;

/// <summary>
/// Writes a plant as the Plant Editor saves it: one file in <c>Assets/Prototypes/Nature/Plants</c> with its design, the species that
/// biomes and foliage zones scatter, and the entity that the spawn menu puts down. All three have the same id.
/// </summary>
public static class PlantFiles
{
    public const string Folder = "Nature/Plants";

    /// <summary>A cactus up to this tall (m) is a shrub: nobody walks into it and it isn't seen from afar.</summary>
    private const float SmallCactus = 1.5f;

    private static readonly ISerializer Writer = new SerializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .WithTypeConverter(new Vector3YamlConverter())
        .WithTypeConverter(new Vector4YamlConverter())
        .WithTypeConverter(new RoundedNumberConverter(4))
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .WithIndentedSequences()
        .Build();

    public static string Write(PlantDesignPrototype design, FoliageSpeciesPrototype species) =>
        $"# Made with the Plant Editor.\n{Item("plantDesign", design)}\n{Item("foliageSpecies", species)}\n{Entity(design.ID)}";

    /// <summary>A design as it is written.</summary>
    public static string Text(PlantDesignPrototype design) => Writer.Serialize(design);

    /// <summary>The entity of a plant, for <see cref="PrototypeManager.RegisterEntityText"/>.</summary>
    public static string Entity(string id) =>
        $"- type: entity\n  id: {id}\n  parent: Plant\n  components:\n  - type: Plant\n    species: {id}\n";

    /// <summary>Writes the file and returns its path.</summary>
    public static string Save(PlantDesignPrototype design, FoliageSpeciesPrototype species) =>
        PrototypeFileWriter.Save(Folder, design.ID, Write(design, species));

    private static string Item(string type, object value) =>
        $"- type: {type}\n" + string.Concat(Writer.Serialize(value).TrimEnd().Split('\n').Select(l => "  " + l.TrimEnd('\r') + "\n"));

    /// <summary>
    /// The species of a design. What <paramref name="was"/> says about where the plant grows and how far it is seen stays; what
    /// follows from the shape is worked out.
    /// </summary>
    public static FoliageSpeciesPrototype Species(PlantDesignPrototype design, FoliageSpeciesPrototype? was, GrownPlant? grown = null)
    {
        bool cactus = design.Kind == PlantKind.Cactus;
        bool tall = design.Kind is PlantKind.Palm or PlantKind.Tree || cactus && design.Height > SmallCactus;
        bool flower = design.Kind == PlantKind.Flower;
        var s = was != null ? StateCopy.Of(was) : new FoliageSpeciesPrototype
        {
            MinSlopeDot = 0.75f,
            MinAltitude = design.Kind == PlantKind.Palm ? 0.8f : 1.5f,
            SinkMeters = tall ? 0.2f : 0.04f,
            AlignToSlope = tall ? 0.05f : 0.4f,
            Lod0Distance = tall ? 60f : (flower ? 38f : 46f),
            // Small plants are gone before a flat picture would pay.
            ImpostorDistance = tall ? 1000f : 0f,
            CrossFadeMeters = 10f,
            WindStrength = cactus ? 0f : tall ? 0.16f : 0.05f,
            WindFlutter = cactus ? 0f : MathF.Min(0.05f, design.LeafLength * 0.05f),
            PomDepth = design.Bark == PlantBark.Smooth ? 0f : 0.025f,
            ShadeTolerance = design.Kind switch
            {
                PlantKind.Palm => 0.25f,
                PlantKind.Tree => 0.45f,
                PlantKind.Vine => 0.80f,
                PlantKind.Bush => 0.72f,
                PlantKind.Cactus => 0.05f,
                _ => 0.30f
            },
            MoisturePreference = design.Kind switch
            {
                PlantKind.Palm => 0.55f,
                PlantKind.Vine => 0.65f,
                PlantKind.Bush => 0.45f,
                PlantKind.Cactus => -0.8f,
                _ => 0.25f
            },
            EdgeAffinity = design.Kind switch
            {
                PlantKind.Flower => 0.65f,
                PlantKind.Bush => 0.45f,
                PlantKind.Vine => 0.35f,
                _ => 0.18f
            },
            CohortSpread = tall ? 0.68f : 0.40f,
            ClumpAffinity = flower ? 0.62f : (tall ? 0.35f : 0.50f)
        };
        (s.ID, s.Plant, s.ModelPath) = (design.ID, design.ID, string.Empty);
        s.Category = tall ? FoliageCategory.Tree : FoliageCategory.Shrub;
        s.Stratum = design.Kind switch
        {
            _ when tall => FoliageStratum.Canopy,
            PlantKind.Flower => FoliageStratum.GroundCover,
            _ => FoliageStratum.Shrub
        };
        if (grown != null)
        {
            var (low, high) = grown.Bounds();
            float reach = MathF.Max(MathF.Max(-low.X, high.X), MathF.Max(-low.Z, high.Z));
            s.CrownRadius = MathF.Round(Math.Clamp(reach * 0.82f, flower ? 0.35f : 0.65f, 8.0f), 2);
        }
        else if (s.CrownRadius <= 0.01f)
        {
            s.CrownRadius = design.Kind switch
            {
                PlantKind.Palm => MathF.Round(Math.Clamp(design.LeafLength * 0.9f, 1.8f, 6.0f), 2),
                PlantKind.Tree => MathF.Round(Math.Clamp((design.BranchLength + design.LeafLength) * 0.82f, 2.0f, 8.0f), 2),
                PlantKind.Flower => 0.45f,
                _ => MathF.Round(Math.Clamp(design.Height * 0.65f, 0.7f, 2.2f), 2)
            };
        }
        s.ColliderKind = tall ? FoliageColliderKind.TrunkCapsule : FoliageColliderKind.None;
        (s.ColliderRadius, s.ColliderHeight) = tall ? (MathF.Max(0.12f, design.StemRadius), MathF.Max(0.5f, design.Height * 0.9f)) : (0f, 0f);
        // Only tall canopy trees/palms cast hardware RT shadows so understory bushes/vines never starve the 32-slot RT shadow budget!
        s.CastShadows = tall;
        return s;
    }
}
