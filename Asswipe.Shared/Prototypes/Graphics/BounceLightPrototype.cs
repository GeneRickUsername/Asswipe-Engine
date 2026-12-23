using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Graphics;

/// <summary>Light that bounces: what is traced live near the camera, and what is kept for a whole space (<c>- type: bounceLight</c>).</summary>
public sealed class BounceLightPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")]
    public string ID { get; set; } = DefaultId;

    /// <summary>Metres between two kept probes, at best. A bigger space has them further apart.</summary>
    public float Spacing = 1f;
    /// <summary>Rays a probe looks along (the square of this), and how many are traced in a frame.</summary>
    public int Directions = 16, RaysPerFrame = 50000;
    /// <summary>Rays traced in a frame for the probes near the camera, and how many each looks along (the square of this).</summary>
    public int LiveRays = 262144, LiveDirections = 8;
    /// <summary>How far they go (m).</summary>
    public float Farthest = 200f;
    /// <summary>How often a new space is traced: the light bounces that many times.</summary>
    public int Bounces = 3;
    /// <summary>Share of the light that what is hit throws back.</summary>
    public float Albedo = 0.5f;
    /// <summary>A probe with more than this share of its rays inside something is inside it itself.</summary>
    public float Buried = 0.25f;

    /// <summary>Seconds in which light goes over to what it is after a change.</summary>
    public float Fade = 0.3f;
    /// <summary>Seconds a lamp has to stay as it is before its light is kept. Until then only the live rays see it.</summary>
    public float SteadyAfter = 1f;
    /// <summary>How far (degrees) the sun moves before its bounced light is traced again.</summary>
    public float SunStep = 1f;
    /// <summary>How far (m) from a wall that is built or broken light is traced again.</summary>
    public float Reach = 10f;
    /// <summary>Seconds between two looks at how big a space is.</summary>
    public float Often = 1f;
}
