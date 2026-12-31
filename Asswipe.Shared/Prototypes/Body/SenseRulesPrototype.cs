using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>What eyes and ears are worth to a body (<c>- type: senseRules</c>).</summary>
public sealed class SenseRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>An eye or ear that works at least this well (0..1) is as good as a whole one.</summary>
    public float FullAt { get; set; } = 0.6f;
    /// <summary>Seconds in which the player's own sight or hearing goes all the way, or comes back.</summary>
    public float ChangeTime { get; set; } = 0.5f;
    /// <summary>The share of its view to a side that a fighter keeps without the eye on that side.</summary>
    public float LostSideView { get; set; } = 0.3f;
}
