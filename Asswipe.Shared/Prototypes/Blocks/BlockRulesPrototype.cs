using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Blocks;

/// <summary>How all blocks take heat and pressure (<c>- type: blockRules</c>). The game uses the one called <see cref="DefaultId"/>.</summary>
public sealed class BlockRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Matching blocks share one temperature while they are within this many degrees of each other.</summary>
    public float SharesHeatWithin = 2f;

    /// <summary>W that pass for each degree between a block and 1 m^2 of pipe running through it.</summary>
    public float PipeHeat = 10f;

    /// <summary>Share (0..1) of a whole block it loses each second at twice the pressure it holds; less when it is only a little over.</summary>
    public float DamagePerSecond = 0.2f;

    /// <summary>It breaks at once at this many times the pressure it holds.</summary>
    public float BreaksAt = 3f;

    /// <summary>Some blocks hold up to this share more than their type says, so a wall doesn't give way all at once.</summary>
    public float StrengthVaries = 0.2f;

    /// <summary>Everyone hears of a block's damage each time it has lost another share this big.</summary>
    public float TellStep = 0.1f;
}
