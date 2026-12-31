using Asswipe.Shared.Data.Tools;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Tools;

/// <summary>A piece of work done with a tool (<c>- type: toolStep</c>).</summary>
public sealed class ToolStepPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    /// <summary>What it asks of a tool, 1 to 5.</summary>
    public Dictionary<ToolRating, int> Needs = new();
    /// <summary>Seconds it takes with a tool that just suits it. 0: done at once.</summary>
    public float Seconds;
}
