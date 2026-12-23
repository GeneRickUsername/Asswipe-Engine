using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Machines;

public enum BoardTool : byte { Solder, Cutter, Pulser, Wire, Screwdriver, Crowbar }

/// <summary>On an item: a tool for working on a machine's board (<c>- type: BoardTool</c>). Taking parts needs only a hand.</summary>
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

    public BoardPartItemComponent()
    {
        Id = string.Empty;
        Value = 1f;
        Max = float.MaxValue;
        Threshold = 1f;
        High = 1.2f;
    }
}
