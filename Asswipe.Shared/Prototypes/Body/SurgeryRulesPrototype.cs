using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Body;

/// <summary>What makes surgery harder, and what goes with it (<c>- type: surgeryRules</c>).</summary>
public sealed class SurgeryRulesPrototype : IPrototype
{
    public const string DefaultId = "Default";

    [YamlMember(Alias = "id")] public string ID { get; set; } = DefaultId;

    /// <summary>The workmanship rules of the medicine skill.</summary>
    public string Workmanship = "Medicine";
    /// <summary>How far (m) someone's shoulders can be from what they work on, and how near a wound has to be to where they point.</summary>
    public float Reach = 1.6f, Near = 0.15f;
    /// <summary>Taken off the roll when the patient is awake, and when they are treating themselves.</summary>
    public int Awake = 20, Self = 20;
    /// <summary>Dirt (0..1) that a tool gets in a wound, and the share of its dirt that a wound gets from it.</summary>
    public float Bloody = 0.6f, Soils = 0.6f;
    /// <summary>A tool with this much heating burns clean, and cleans others.</summary>
    public int CleansAt = 3;
    /// <summary>Damage of the stump when a blow cuts an arm or leg off.</summary>
    public float StumpHurts = 15f;
    /// <summary>The material that cleans tools.</summary>
    public string Cleaner = "Swab";
}
