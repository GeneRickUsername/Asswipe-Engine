using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Graphics;

/// <summary>Light that bounces, and how it is remembered (<c>- type: bounceLight</c>).</summary>
public sealed class BounceLightPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")]
    public string ID { get; set; } = DefaultId;

    /// <summary>Rays traced in a frame, at most. Nothing is traced where nothing changes.</summary>
    public int RaysPerFrame = 300000;
    /// <summary>Memory (MB) for remembered light. 1 MB holds 256 chunks of 4 x 4 x 4 probes.</summary>
    public int Megabytes = 256;
    /// <summary>How often a chunk is traced after a change until it is left alone. Every time light also gets one bounce further.</summary>
    public int Passes = 18;
    /// <summary>Up to this far (m) from the camera probes are 1 m apart. Twice as far they are 2 m apart, and so on.</summary>
    public float Near = 24f;
    /// <summary>Seconds a chunk still counts as in sight after a pixel last used it.</summary>
    public float SeenFor = 1f;

    /// <summary>How far rays go (m).</summary>
    public float Farthest = 200f;
    /// <summary>Share of the light that a perfectly white surface throws back. Others do by their colour.</summary>
    public float Albedo = 0.85f;
    /// <summary>A probe with more than this share of its rays inside something is inside it itself.</summary>
    public float Buried = 0.25f;

    /// <summary>A light that has been as it is for this long (s) changes suddenly. One that changes sooner does it all the time.</summary>
    public float SteadyAfter = 1f;
    /// <summary>How far (degrees) the sun moves before its bounced light is traced again.</summary>
    public float SunStep = 1f;
    /// <summary>How far (m) light is traced again round a wall that is built or broken, past the range of a lamp that changed, and round
    /// something that moves.</summary>
    public float WallReach = 10f, LampReach = 4f, MoverReach = 3f;

    /// <summary>Remembered chunks looked through in a frame for ground that is drawn anew, about. A lot of it at once, as when a wormhole
    /// comes into view, takes several frames, the nearest first. Until its turn the light there stays as it was.</summary>
    public int GroundChecks = 10000;

    /// <summary>A wormhole that turns a ray by less than this (radians) leaves it straight, which saves a second ray.</summary>
    public float LeastBend = 0.1f;
    /// <summary>How far (m) from a mouth light is traced again when a wormhole opens or closes, or when something changes this near its other
    /// side.</summary>
    public float MouthReach = 15f;
}
