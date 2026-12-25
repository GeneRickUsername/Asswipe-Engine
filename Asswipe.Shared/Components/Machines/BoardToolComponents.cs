using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Machines;

public enum BoardTool : byte { Pulser, Wire, Axle }

/// <summary>On an item: something made for a machine's board and nothing else (<c>- type: BoardTool</c>). The rest of the
/// work there goes by tool ratings (<see cref="Tools.ToolComponent"/>), and taking parts needs only a hand.</summary>
[NotReplicated]
public struct BoardToolComponent : IComponent
{
    public BoardTool Tool;
}

/// <summary>On an item: the cover of a <see cref="BoardBayComponent"/> (<c>- type: BayCover</c>).</summary>
[NotReplicated]
public struct BayCoverComponent : IComponent { }

/// <summary>On an item: a loose board part (<c>- type: BoardPartItem</c>), with the settings it will have on a board.</summary>
[NotReplicated]
public struct BoardPartItemComponent : IComponent
{
    public string Id;
    public BoardPartKind Kind;
    public float Value, Min, Max, Threshold, High;
    /// <summary>A chip's kind, and its mind once it has been on a board.</summary>
    public string Chip;
    [YamlDotNet.Serialization.YamlIgnore] public Entity? Mind { get; set; }

    public BoardPartItemComponent()
    {
        Id = Chip = string.Empty;
        Value = 1f;
        Max = float.MaxValue;
        Threshold = 1f;
        High = 1.2f;
    }
}
