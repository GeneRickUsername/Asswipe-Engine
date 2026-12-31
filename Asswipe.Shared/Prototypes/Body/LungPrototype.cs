using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>A kind of lung (<c>- type: lung</c>): what it breathes, what it gives back and how thin the air may be.</summary>
public sealed class LungPrototype : IPrototype
{
    public const string DefaultId = "Human";

    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>The gas it needs, and loads the blood with.</summary>
    public string TakesIn = "Oxygen";

    /// <summary>Pressure of that gas (kPa) from which it works fully, and under which it does nothing.</summary>
    public float WorksAbove = 16f;
    public float StopsBelow = 5f;

    /// <summary>Gas to litres breathed out for each litre taken in.</summary>
    public Dictionary<string, float> GivesBack = new() { ["CarbonDioxide"] = 0.85f };

    /// <summary>Litres a minute the body takes in at rest, and at the most.</summary>
    public float RestUse = 0.3f;
    public float MostUse = 3f;

    /// <summary>Litres it takes to make good all of the blood's oxygen after the limbs spent it.</summary>
    public float LitresPerEffort = 0.39f;

    /// <summary>Seconds in which the other gases in the blood get two thirds (1 - 1/e) of the way to what the air holds.</summary>
    public float MixSeconds = 5f;

    /// <summary>Gases that never pass into the blood.</summary>
    public List<string> KeepsOut = new();

    /// <summary>How much of a full breath this air gives (0..1).</summary>
    public float ShareAt(float pressure) => Math.Clamp((pressure - StopsBelow) / MathF.Max(1e-3f, WorksAbove - StopsBelow), 0f, 1f);
}
