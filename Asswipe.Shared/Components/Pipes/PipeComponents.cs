using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Pipes;
using Asswipe.Shared.Systems.Pipes;
using Asswipe.Shared.Network;
using Asswipe.Shared.Prototypes.Pipes;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Pipes;

/// <summary>The pipes of a block grid. Change them through <see cref="PipeSystem"/>.</summary>
public struct PipeGridComponent : IComponent
{
    public PipeGrid Grid = new();

    public PipeGridComponent() { }
}

/// <summary>The nets of a <see cref="PipeGridComponent"/>. Only whoever runs the world has them: the server, or single player.</summary>
[NotReplicated]
public struct PipeMapComponent : IComponent
{
    public PipeMap Map;
    /// <summary>Time (s) not yet stepped through.</summary>
    public float Waiting;
    /// <summary>The same for heat, which has longer steps.</summary>
    public float HeatWaiting;
}

/// <summary>Pipes for maps and ship files (<c>- type: PipeLayout</c>), made into a <see cref="PipeGridComponent"/> when it spawns.</summary>
[NotReplicated]
public struct PipeLayoutComponent : IComponent
{
    public List<PipeRun> Runs = new();

    public PipeLayoutComponent() { }
}

/// <summary>A straight line of one part. Only its two ends join the runs listed before it.</summary>
public sealed class PipeRun
{
    public ProtoId<PipePartPrototype> Part { get; set; }
    /// <summary>First and last cell, [x, y, z]. Leave <c>to</c> out for a single cell.</summary>
    public List<int> From { get; set; } = new();
    public List<int> To { get; set; } = new();
    public BlockSide Facing { get; set; } = BlockSide.Down;
    public bool On { get; set; } = true;
    /// <summary>Litres its net starts with: substance id to litres.</summary>
    public Dictionary<string, float> Holds { get; set; } = new();
}
