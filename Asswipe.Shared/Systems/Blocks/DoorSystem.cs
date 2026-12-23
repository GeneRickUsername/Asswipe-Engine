using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Building;

namespace Asswipe.Shared.Systems.Blocks;

/// <summary>People opening and shutting door blocks by hand.</summary>
public sealed class DoorSystem : EntitySystem
{
    [Dependency] private BlockGridSystem _blocks = default!;
    [Dependency] private BuildingSystem _building = default!;

    public override void RegisterSystem() { }

    public bool TryDoor(Entity grid, BlockCell cell, out bool open)
    {
        open = false;
        if (!_blocks.TryGrid(grid, out var blocks) || blocks[cell] is var block && block.IsEmpty) return false;
        open = block.Open;
        return Core.Blocks.Find(blocks.IdOf(block)) is { Door: true };
    }

    /// <summary>The middle of a door's cell in the world.</summary>
    public Vector3D<double> PointOf(Entity grid, BlockCell cell) => BlockGridSystem.ToWorld(grid.Get<TransformComponent>(), cell.Center);

    /// <summary>Whether any of the door's cell is as near the actor's shoulders as they can work, give or take <paramref name="slack"/> (m).</summary>
    public bool InReach(Entity actor, Entity grid, BlockCell cell, float slack = 0f)
    {
        Vector3 from = BlockGridSystem.ToGrid(grid.Get<TransformComponent>(), BuildingSystem.Shoulders(actor, _building.Rules));
        return Vector3.Distance(from, Vector3.Clamp(from, cell.Corner, cell.Corner + Vector3.One)) <= _building.Rules.Reach + slack;
    }

    /// <summary>
    /// Opens or shuts a door. A door standing in a wall goes together with the door blocks above and below it that face the
    /// same way, so that a doorway two blocks tall is one door. False when nothing changed.
    /// </summary>
    public bool Use(Entity grid, BlockCell cell, bool open)
    {
        if (!TryDoor(grid, cell, out _)) return false;
        var blocks = grid.Get<BlockGridComponent>().Grid;
        var facing = blocks[cell].Facing;
        bool changed = _blocks.SetOpen(grid, cell, open);
        if (facing is BlockSide.Up or BlockSide.Down) return changed;
        foreach (var way in new[] { BlockSide.Up, BlockSide.Down })
            for (var next = cell.Next(way); TryDoor(grid, next, out _) && blocks[next].Facing == facing; next = next.Next(way))
                changed |= _blocks.SetOpen(grid, next, open);
        return changed;
    }
}
