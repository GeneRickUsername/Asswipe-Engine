using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Nature;

public enum FoliageCategory : byte
{
    Tree = 0,
    Shrub = 1,
    Grass = 2,
    Rock = 3
}

/// <summary>Ecological vertical stratum used for canopy light filtering, ecotone edges, and plant editor species placement.</summary>
public enum FoliageStratum : byte
{
    Auto = 0,
    Canopy = 1,
    Understory = 2,
    Shrub = 3,
    GroundCover = 4,
    Rock = 5
}

public enum FoliageColliderKind : byte
{
    None = 0,
    TrunkCapsule = 1,
    BoulderSphere = 2
}

/// <summary>
/// Data-driven definition of a scatterable planetary foliage or rock species (loaded from <c>Assets/Prototypes/Nature/*.yml</c>).
/// Works identically with starter templates and TreeGen Studio <c>.glb</c> exports: swap <see cref="ModelPath"/> to any
/// multi-material <c>.glb</c> and LOD0 PBR textures, alpha cutout, wind sway, and hemi-octahedral impostors update automatically.
/// </summary>
public sealed class FoliageSpeciesPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Path to the <c>.glb</c> model (relative to working directory, e.g. <c>Assets/Models/Nature/oak_tree.glb</c>).</summary>
    public string ModelPath { get; set; } = string.Empty;

    /// <summary>A plant of the Plant Editor (<see cref="PlantDesignPrototype"/>) instead of a <see cref="ModelPath"/>.</summary>
    public string Plant { get; set; } = string.Empty;

    /// <summary>
    /// Optional external texture overrides (e.g. <c>Assets/Textures/Nature/oak_bark_albedo.png</c>) so textures can live
    /// separately from <c>.glb</c> meshes for easy viewing/editing. When empty, embedded/referenced textures inside the
    /// <c>.glb</c> (such as TreeGen Studio exports) are loaded automatically.
    /// </summary>
    public string? BarkAlbedoPath { get; set; }
    public string? BarkNormalHeightPath { get; set; }
    public string? LeafAlbedoPath { get; set; }
    public string? LeafNormalHeightPath { get; set; }

    public FoliageCategory Category { get; set; } = FoliageCategory.Tree;

    /// <summary>Uniform random scale range.</summary>
    public float MinScale { get; set; } = 0.85f;
    public float MaxScale { get; set; } = 1.25f;

    /// <summary>Minimum <c>dot(terrainNormal, planetUp)</c> allowed (1 = flat, 0 = vertical cliff).</summary>
    public float MinSlopeDot { get; set; } = 0.82f;

    /// <summary>Allowed altitude band in meters above sea level.</summary>
    public float MinAltitude { get; set; } = 1.5f;
    public float MaxAltitude { get; set; } = 600f;

    /// <summary>Embed depth into the terrain (m) so trunks and boulders never float on slopes.</summary>
    public float SinkMeters { get; set; } = 0.25f;

    /// <summary>0 = upright along planet up, 1 = aligned to terrain normal.</summary>
    public float AlignToSlope { get; set; } = 0.08f;

    /// <summary>Max distance (m) for full 3D mesh (LOD0).</summary>
    public float Lod0Distance { get; set; } = 75f;

    /// <summary>Max distance (m) for auto-baked hemi-octahedral impostor (0 = no impostor, fades out after LOD0).</summary>
    public float ImpostorDistance { get; set; } = 1400f;

    /// <summary>Bayer-dithered cross-fade width (m) between LOD0 and Impostor.</summary>
    public float CrossFadeMeters { get; set; } = 14f;

    /// <summary>Alpha cutout threshold for leaf cards.</summary>
    public float AlphaCutoff { get; set; } = 0.45f;

    /// <summary>Trunk bend sway amplitude (m) and high-frequency leaf flutter intensity.</summary>
    public float WindStrength { get; set; } = 0.14f;
    public float WindFlutter { get; set; } = 0.045f;

    /// <summary>Streamed physics collider shape around nearby characters/bodies.</summary>
    public FoliageColliderKind ColliderKind { get; set; } = FoliageColliderKind.TrunkCapsule;
    public float ColliderRadius { get; set; } = 0.34f;
    public float ColliderHeight { get; set; } = 5.0f;

    /// <summary>Whether nearby LOD0 instances are submitted into the hardware ray-tracing TLAS for shadows.</summary>
    public bool CastShadows { get; set; } = true;

    /// <summary>Optional fallback/modulation tints (RGBA) applied to bark/rock and leaf submeshes.</summary>
    public Vector4 BarkTint { get; set; } = Vector4.One;
    public Vector4 LeafTint { get; set; } = Vector4.One;

    /// <summary>G-buffer SurfaceLighting material ID for bark/solid submeshes (default 3 = Wood, 12 = Terrain) and leaves (13 = Foliage SSS).</summary>
    public int SolidMaterialId { get; set; } = 3;
    public int LeafMaterialId { get; set; } = 13;

    /// <summary>Per-cell texel resolution when auto-baking the 8x8 hemi-octahedral impostor atlas (default 128 -> 1024x1024).</summary>
    public int ImpostorCellSize { get; set; } = 128;

    /// <summary>Parallax Occlusion Mapping depth in UV-space (0 = off; uses normal.a height/displacement channel when available).</summary>
    public float PomDepth { get; set; } = 0.035f;

    /// <summary>Enables curved-surface Silhouette POM (carves jagged rock/convex silhouettes from sparse spherical meshes).</summary>
    public bool SilhouettePom { get; set; } = false;

    /// <summary>Curvature factor for <see cref="SilhouettePom"/> (higher = tighter convex silhouette clipping on sparse spheres).</summary>
    public float SilhouetteCurvature { get; set; } = 0.85f;

    // -------------------------------------------------------------------------
    // Ecological growth & forest composition traits (optional; smart defaults
    // allow any Plant Editor species to join forest stratification automatically)
    // -------------------------------------------------------------------------

    /// <summary>Vertical forest stratum (Auto infers Canopy/Shrub/GroundCover/Rock from <see cref="Category"/>).</summary>
    public FoliageStratum Stratum { get; set; } = FoliageStratum.Auto;

    /// <summary>Horizontal crown/exclusion radius (m) at scale 1.0 for inter-tree self-thinning competition.</summary>
    public float CrownRadius { get; set; } = 0f;

    /// <summary>0 = sun-loving pioneer/edge/gap species; 1 = shade-tolerant deep-canopy understory/climax species.</summary>
    public float ShadeTolerance { get; set; } = 0.40f;

    /// <summary>-1 = dry ridges &amp; rocky slopes; 0 = neutral; +1 = moist valleys, gullies &amp; concave swales.</summary>
    public float MoisturePreference { get; set; } = 0.0f;

    /// <summary>0..1 affinity for sunlit woodland edges (ecotones) and internal canopy blowdown gaps.</summary>
    public float EdgeAffinity { get; set; } = 0.15f;

    /// <summary>0..1 strength of reverse-J age/size cohort distribution (veteran giants + canopy + regenerating saplings).</summary>
    public float CohortSpread { get; set; } = 0.50f;

    /// <summary>0..1 local seed-dispersal / micro-grove clumping bias.</summary>
    public float ClumpAffinity { get; set; } = 0.30f;

    [YamlIgnore]
    public FoliageStratum EffectiveStratum => Stratum != FoliageStratum.Auto ? Stratum : Category switch
    {
        FoliageCategory.Tree => FoliageStratum.Canopy,
        FoliageCategory.Shrub => FoliageStratum.Shrub,
        FoliageCategory.Grass => FoliageStratum.GroundCover,
        _ => FoliageStratum.Rock
    };

    [YamlIgnore]
    public float EffectiveCrownRadius => CrownRadius > 0.01f ? CrownRadius : Category switch
    {
        FoliageCategory.Tree => 3.2f,
        FoliageCategory.Shrub => 1.0f,
        FoliageCategory.Rock => 1.25f,
        _ => 0.4f
    };
}
