using Asswipe.Shared.Data.Machines;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Machines;

/// <summary>A kind of chip (<c>- type: chip</c>): its size, its pins, and where its behavior is.</summary>
public sealed class ChipPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;

    /// <summary>What a wire calls it (a chip printer is told what to print by this), and what people do.</summary>
    public int Number;
    public string Name = string.Empty;
    /// <summary>Its size in small squares.</summary>
    public int Width = 4, Height = 3;
    /// <summary>Its pins, clockwise from the notch: at most one for each square on the edge except the corners.</summary>
    public List<ChipPin> Pins = new();
    /// <summary>The entity that is the chip's mind: its data and the components its system looks for.</summary>
    public string Mind = string.Empty;
    /// <summary>The loose chip.</summary>
    public string Item = string.Empty;
    /// <summary>What printing one takes: pieces of metal and seconds.</summary>
    public int Metal = 2;
    public float Seconds = 10f;
}
