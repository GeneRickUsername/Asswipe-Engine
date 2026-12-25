using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// On a chip's mind (<c>- type: ChipDisplay</c>): the picture it draws for screens. Its screen pin carries only
/// <see cref="Number"/>, and any screen that gets it on its in pin shows the page with these values
/// (<see cref="Systems.Machines.ChipDisplaySystem"/>).
/// </summary>
[NotReplicated]
public struct ChipDisplayComponent : IComponent
{
    /// <summary>The chip's pin that goes to screens.</summary>
    public string Pin = "screen";

    /// <summary>What its wire calls this picture. No two chips share one; 0 until it first shows something.</summary>
    [YamlIgnore] public int Number { get; set; }
    /// <summary>The page it shows, by its number, and what fills in the page's {0}, {1}...</summary>
    [YamlIgnore] public int Page { get; set; }
    [YamlIgnore] public float[] Values { get; set; } = [];

    public ChipDisplayComponent() { }
}
