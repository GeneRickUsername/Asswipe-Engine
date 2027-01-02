using System.Numerics;

namespace Asswipe.Shared.Components.Ground;

public enum FoliageZoneShape : byte
{
    Sphere = 0,
    Cylinder = 1,
    Box = 2
}

/// <summary>
/// Authorable scatter modifier zone placed in map YAML, LevelStamps, or the Map Editor to suppress (clearings, roads,
/// bases) or promote (oases, ancient groves, rocky outcrops) planetary foliage scatter with priority and soft falloff.
/// </summary>
public struct FoliageZoneComponent : IComponent
{
    public FoliageZoneShape Shape = FoliageZoneShape.Cylinder;

    /// <summary>Radius in meters (used for <see cref="FoliageZoneShape.Sphere"/> and <see cref="FoliageZoneShape.Cylinder"/>).</summary>
    public float Radius = 30f;

    /// <summary>Half-extents in local meters (used for <see cref="FoliageZoneShape.Box"/>, and Y is half-height for Cylinder).</summary>
    public Vector3 HalfExtents = new(30f, 50f, 30f);

    /// <summary>Outer transition band in meters where the zone smoothly blends into surrounding scatter.</summary>
    public float Falloff = 8f;

    /// <summary>Higher-priority zones override lower-priority ones (e.g. a clearing at priority 10 inside a grove at priority 1).</summary>
    public int Priority = 0;

    /// <summary>Multiplier on scatter density (0 = full clearing, 1 = unchanged, &gt;1 = dense promoted grove).</summary>
    public float DensityMultiplier = 0f;

    /// <summary>Multiplier on instance scale inside the zone (e.g. 1.35 for ancient trees, 0.65 for stunted scrub).</summary>
    public float ScaleMultiplier = 1f;

    /// <summary>Species IDs promoted inside this zone even if the local biome doesn't spawn them (at <see cref="PromotedDensityPerHectare"/>).</summary>
    public List<string>? PromoteSpecies = null;

    /// <summary>Density per hectare used when <see cref="PromoteSpecies"/> injects species not native to the local biome.</summary>
    public float PromotedDensityPerHectare = 55f;

    /// <summary>Specific species IDs suppressed inside this zone. Empty + <see cref="DensityMultiplier"/> == 0 suppresses everything.</summary>
    public List<string>? ExcludeSpecies = null;

    /// <summary>Optional deterministic seed offset inside this zone.</summary>
    public int SeedOffset = 0;

    /// <summary>Optional tint override blended onto foliage inside this zone (W = blend weight 0..1).</summary>
    public Vector4 TintOverride = Vector4.Zero;

    public FoliageZoneComponent() { }
}
