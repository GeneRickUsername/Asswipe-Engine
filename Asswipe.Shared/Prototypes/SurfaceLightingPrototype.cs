using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes;

/// <summary>
/// One row of the material-ID lighting LUT (Fox Engine style). The g-buffer stores only a material ID per pixel
/// (RT2.B); the lighting pass looks the rest up here: specular colour, metalness, fresnel and sub-surface scattering.
/// The per-surface defaults the g-buffer writes per pixel (specular, translucency, view-dependent roughness) come from
/// here too, keyed by <see cref="ID"/> = the SurfaceMaterial name (Flesh, Metal, ...). See
/// Assets/Prototypes/Materials/SurfaceLighting.yml.
/// </summary>
public class SurfaceLightingPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Row of the LUT, = the value written to RT2.B. 0 = pixels without a surface material; surface types are type + 1.</summary>
    public int MaterialId;

    // ---- Lighting pass (LUT) ----

    /// <summary>Tint of the specular reflection of non-metals (F0 = 0.08 * specular * tint, so specular 0.5 gives 4%).</summary>
    public Vector3 SpecularTint = Vector3.One;

    /// <summary>0..1: how much the reflection takes the albedo's colour (1 = metal, the albedo is the F0).</summary>
    public float Metalness;

    /// <summary>0..1: strength of the brighter reflection at grazing angles (Schlick fresnel).</summary>
    public float Fresnel = 1f;

    /// <summary>Diffuse left on a fully metallic pixel (there is no image-based lighting yet, so metal would go black).</summary>
    public float MetalDiffuse = 0.3f;

    /// <summary>Colour light picks up while scattering under the surface (skin: red).</summary>
    public Vector3 ScatterColor = Vector3.One;

    /// <summary>How far round the terminator scattered light wraps, at translucency 1 (0..1).</summary>
    public float ScatterWrap;

    // ---- Per-pixel defaults the g-buffer writes ----

    /// <summary>Specular intensity (RT2.G) before dirt, wetness and damage change it. 0.5 = 4% reflectance.</summary>
    public float Specular = 0.5f;

    /// <summary>Sub-surface scattering translucency (RT2.A). Only skin and hair should need it.</summary>
    public float Translucency;

    /// <summary>View-dependent roughness coefficient (RT1.A): how much rougher the surface gets toward grazing angles.</summary>
    public float ViewRoughness;
}
