using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Building;

/// <summary>Something to build with (<c>- type: buildMaterial</c>).</summary>
public sealed class BuildMaterialPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    public string Name = string.Empty;
    /// <summary>The entity that is a stack of it.</summary>
    public string Item = string.Empty;
    /// <summary>What it is made of, and kg of one. Steps give back as much of a substance as they took, scrap included.</summary>
    public string Of = string.Empty;
    public float Kg = 1f;
    /// <summary>The material that is left when it is ruined. Empty: nothing of use.</summary>
    public string ScrapsTo = string.Empty;
    /// <summary>Most in one stack.</summary>
    public int Stack = 20;
}
