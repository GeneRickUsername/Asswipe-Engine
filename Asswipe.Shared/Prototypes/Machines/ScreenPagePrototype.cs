using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Machines;

/// <summary>A page a chip can put on a screen by its number (<c>- type: screenPage</c>).</summary>
public sealed class ScreenPagePrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    /// <summary>What the chip sends to show it. No two pages share one.</summary>
    public int Number;
    public List<PageLine> Lines = new();
    /// <summary>How the page reads each of the screen's value pins.</summary>
    public List<PageValueKind> Values = new();
    /// <summary>The page takes what is typed.</summary>
    public bool Typing;
}
