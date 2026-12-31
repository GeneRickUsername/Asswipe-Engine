using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Gravity;

/// <summary>How gravity takes hold of bodies (<c>- type: gravityRules</c>).</summary>
public sealed class GravityRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>How deep into a gravity box its pull is full (m).</summary>
    public float Border = 1f;
    /// <summary>How fast a body turns toward a new up (degrees a second).</summary>
    public float TurnSpeed = 240f;
    /// <summary>Below this much pull (g) a body keeps the up it had.</summary>
    public float Weightless = 0.1f;
    /// <summary>How far above the feet a body's center of mass is (m). Gravity is read there, and it turns about it in the air.</summary>
    public float CenterHeight = 0.95f;
    /// <summary>How far below it something let go of looks for a floor (m).</summary>
    public float LongestDrop = 60f;
}
