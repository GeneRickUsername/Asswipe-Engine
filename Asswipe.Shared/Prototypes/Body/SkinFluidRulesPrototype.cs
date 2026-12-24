using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>How fluids get onto the skin and from one body to another (<c>- type: skinFluidRules</c>).</summary>
public sealed class SkinFluidRulesPrototype : IPrototype
{
    public const string DefaultId = "SkinFluids";

    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Hit shapes this near each other (m) count as touching. The skin lies a little outside of them.</summary>
    public float TouchGap { get; set; } = 0.03f;
    /// <summary>A drop this near (m) to where two bodies touch goes over to the other one.</summary>
    public float TouchReach { get; set; } = 0.07f;
    /// <summary>How far (m) a body reaches from its first bone, to tell early that two are apart.</summary>
    public float BodyReach { get; set; } = 2.5f;
    /// <summary>A drop can land on the body it came from once it is this far (m) away from where it left.</summary>
    public float LeaveDistance { get; set; } = 0.25f;
    /// <summary>Drops of a fluid that land this near each other (m) run on as one.</summary>
    public float MergeDistance { get; set; } = 0.04f;
    /// <summary>Drops that get their place on the skin in one frame. The others wait.</summary>
    public int LandingsPerFrame { get; set; } = 4;
    /// <summary>Water in one drop of rain. Few of them are drawn, so each stands for many.</summary>
    public float RainDropLitres { get; set; } = 0.0002f;
}
