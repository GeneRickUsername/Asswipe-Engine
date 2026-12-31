using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Ground;

/// <summary>How the ground of planets is shaped (<c>- type: groundRules</c>). The planet itself says how large and how high.</summary>
public sealed class GroundRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>Width of the map of continents and mountain ranges, in points. It is half as high.</summary>
    public int MapWidth = 1024;
    /// <summary>How far mountains and trenches reach from the border of two plates (m), and at most as a share of the radius.</summary>
    public float BeltWidth = 300_000f, BeltShare = 0.12f;
    /// <summary>How much the plates push up and pull down, as a share of the planet's height range.</summary>
    public float Uplift = 0.4f, Trench = 0.35f, Rift = 0.3f;
    /// <summary>Height of the unevenness inside a plate, as a share of the planet's height range.</summary>
    public float PlateRelief = 0.22f;
    /// <summary>How steep hills are: on plains, and in mountains.</summary>
    public float Plain = 0.05f, Rugged = 0.3f;
    /// <summary>The highest a single hill gets, as a share of the planet's height range.</summary>
    public float HillShare = 0.12f;
    /// <summary>How much smaller hills get on a slope. It is what cuts gullies and leaves valley floors smooth.</summary>
    public float Erosion = 1.6f;
    /// <summary>The smallest bumps (m), and how steep the ones under <see cref="BumpsBelow"/> (m) are.</summary>
    public float Smallest = 3f, BumpsBelow = 12f, BumpSteepness = 0.035f;
    /// <summary>Distance between two points of the ground that is stood on (m).</summary>
    public float Step = 1f;
}
