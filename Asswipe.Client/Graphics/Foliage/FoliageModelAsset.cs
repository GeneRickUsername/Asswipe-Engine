using System.Numerics;
using Asswipe.Shared.Prototypes.Nature;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Foliage;

/// <summary>Decoded RGBA8 image kept temporarily on CPU while baking hemi-octahedral impostors.</summary>
public sealed record CpuRgbaImage(byte[] Data, int Width, int Height, bool HasTransparentPixels, bool HasVaryingAlpha);

/// <summary>One material primitive inside a loaded <see cref="FoliageModelAsset"/> (e.g., Bark vs Alpha-Cutout Leaf Cards).</summary>
public sealed class FoliageSubmesh
{
    public uint MeshId { get; init; }
    public uint AlbedoTexId { get; init; }
    public uint NormalHeightTexId { get; init; }
    public bool IsLeafCard { get; init; }
    public bool DoubleSided { get; init; }
    public bool HasNormalMap { get; init; }
    public bool HasHeightMap { get; init; }
    public float Roughness { get; init; } = 0.78f;
    public float AlphaCutoff { get; init; } = 0.45f;
    public int MaterialId { get; init; } = 3;
    public Vector4 Tint { get; init; } = Vector4.One;

    /// <summary>Descriptor set binding: 0 = FoliageInstance SSBO, 1 = Albedo sampler2DArray, 2 = NormalHeight sampler2DArray.</summary>
    public DescriptorSet DescriptorSet;
}

/// <summary>
/// Fully loaded planetary foliage or rock species ready for GPU-instanced LOD0 rendering, auto-baked 8×8 hemi-octahedral
/// impostor rendering, and nearby TLAS ray-traced shadows.
/// </summary>
public sealed class FoliageModelAsset
{
    public required FoliageSpeciesPrototype Species { get; init; }
    public required FoliageSubmesh[] Submeshes { get; init; }

    /// <summary>Solid static mesh ID (trunks/branches/boulders) used for nearby hardware ray-traced shadows in TLAS (mask 0xFF).</summary>
    public uint ShadowMeshId { get; init; }

    /// <summary>Leaf-card canopy static mesh ID used for ground/player shadows in TLAS with <see cref="Asswipe.Client.Managers.SceneRayTracingManager.MaskCanopy"/> so canopy pixels skip opaque quad self-shadowing in hardware.</summary>
    public uint ShadowCanopyMeshId { get; init; }

    /// <summary>Average color for ray-traced GI/reflections on the shadow BLAS.</summary>
    public Vector3 ShadowColor { get; init; } = new(0.24f, 0.34f, 0.16f);

    /// <summary>Object-space bounding sphere encompassing the entire tree/boulder (used for frustum culling and impostor billboards).</summary>
    public Vector3 BoundsCenter { get; init; }
    public float BoundsRadius { get; init; }
    public float BoundsHeight { get; init; }

    /// <summary>Auto-baked 8×8 hemi-octahedral impostor atlas textures (0 if ImpostorDistance &lt;= 0).</summary>
    public uint ImpostorAlbedoTexId { get; init; }
    public uint ImpostorNormalDepthTexId { get; init; }
    public int ImpostorGridSize { get; init; } = 8;

    /// <summary>Hierarchical skeletal wind bones (trunk -> branch -> twig -> root) for the foliage skeleton debug overlay.</summary>
    public Asswipe.Shared.Nature.PlantWindBone[]? WindBones { get; init; }

    /// <summary>Descriptor set binding: 0 = ImpostorInstance SSBO, 1 = ImpostorAlbedoArray, 2 = ImpostorNormalDepthArray.</summary>
    public DescriptorSet ImpostorDescriptorSet;
}
