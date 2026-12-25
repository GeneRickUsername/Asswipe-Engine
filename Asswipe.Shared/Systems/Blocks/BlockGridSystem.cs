using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Events.Blocks;

namespace Asswipe.Shared.Systems.Blocks;

/// <summary>Builds grids from their layouts and changes their blocks. Every change raises <see cref="BlockChangedEvent"/> on the grid.</summary>
public sealed class BlockGridSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -145;

    private static readonly QueryDescription Unbuilt = new QueryDescription().WithAll<BlockLayoutComponent, TransformComponent>().WithNone<BlockGridComponent>();
    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BlockGridComponent, TransformComponent>();

    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Unbuilt, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch) AddComponent(e, new BlockGridComponent { Grid = Build(e.Get<BlockLayoutComponent>()) });
    }

    public BlockGrid Build(BlockLayoutComponent layout)
    {
        var grid = new BlockGrid();
        for (int y = 0; y < layout.Floors.Count; y++)
        for (int z = 0; z < layout.Floors[y].Count; z++)
        for (int x = 0; x < layout.Floors[y][z].Length; x++)
        {
            if (!layout.Legend.TryGetValue(layout.Floors[y][z][x].ToString(), out var entry)) continue;
            if (entry.Block.Id is not { } id || Core.Blocks.Find(id) == null) { LogWarning($"Block layout: unknown block '{entry.Block}'."); continue; }
            grid[new BlockCell(x, y, z)] = new Block(grid.TypeOf(id), entry.Facing, entry.Open);
        }
        return grid;
    }

    // ------------------------------------------------------------------ changing

    /// <summary>Puts a block in an empty cell. False when the cell is taken or there is no such block.</summary>
    public bool Place(Entity ent, BlockCell cell, string block, BlockSide facing)
    {
        if (!TryGrid(ent, out var grid) || !grid[cell].IsEmpty || Core.Blocks.Find(block) == null) return false;
        Change(ent, cell, new Block(grid.TypeOf(block), facing));
        return true;
    }

    /// <summary>Puts another block where one is, the same way round.</summary>
    public bool Swap(Entity ent, BlockCell cell, string block, ushort detail = 0)
    {
        if (!TryGrid(ent, out var grid) || grid[cell].IsEmpty || Core.Blocks.Find(block) == null) return false;
        Change(ent, cell, new Block(grid.TypeOf(block), grid[cell].Facing), detail);
        return true;
    }

    public bool Break(Entity ent, BlockCell cell)
    {
        if (!TryGrid(ent, out var grid) || grid[cell].IsEmpty) return false;
        Change(ent, cell, Block.Empty);
        return true;
    }

    /// <summary>Opens or shuts a door block.</summary>
    public bool SetOpen(Entity ent, BlockCell cell, bool open)
    {
        if (!TryGrid(ent, out var grid) || grid[cell] is var block && (block.IsEmpty || block.Open == open)) return false;
        if (Core.Blocks.Find(grid.IdOf(block)) is not { Door: true }) return false;
        Change(ent, cell, block.WithOpen(open), grid.DetailAt(cell));
        return true;
    }

    /// <summary>
    /// Sets how whole (0..1) a block is. On the way down it may crack, and at 0 it breaks, by its prototype. <see cref="BlockDamagedEvent"/> is only raised when that passes
    /// another whole <paramref name="step"/>.
    /// </summary>
    public void Damage(Entity ent, BlockCell cell, float integrity, float step)
    {
        if (!TryGrid(ent, out var grid) || grid[cell].IsEmpty) return;
        string id = grid.IdOf(grid[cell]);
        if (Core.Blocks.Find(id) is { } block)
        {
            if (integrity <= 0f && Core.Blocks.Find(block.BreaksTo) != null)
            {
                Swap(ent, cell, block.BreaksTo);
                var shed = new BlockShedEvent(cell, id);
                EventBus.Raise(ent, ref shed);
                return;
            }
            if (integrity > 0f && integrity <= block.CracksAt && Core.Blocks.Find(block.CracksTo) != null)
            {
                // One edge gives way: which one is up to where it is, so that everyone sees the same.
                var facing = grid[cell].Facing;
                var edges = Enumerable.Range(0, BlockSides.Count).Select(s => (BlockSide)s).Where(s => (BlockSeams.All(facing) & s.Bit()) != 0).ToList();
                var open = edges[Math.Abs(cell.X * 7 + cell.Y * 13 + cell.Z * 31) % edges.Count];
                Swap(ent, cell, block.CracksTo, (ushort)(BlockSeams.All(facing) & ~open.Bit()));
            }
        }
        if (integrity <= 0f) { Break(ent, cell); return; }
        int Steps(double whole) => (int)Math.Ceiling(whole / Math.Max(step, 0.001f));
        bool seen = Steps(grid.IntegrityAt(cell)) != Steps(integrity);
        grid.SetIntegrity(cell, integrity, seen);
        if (!seen) return;
        var ev = new BlockDamagedEvent(cell, integrity);
        EventBus.Raise(ent, ref ev);
    }

    /// <summary>Sets a block's damage as the server says it is.</summary>
    public void ApplyDamage(Entity ent, BlockCell cell, float integrity)
    {
        if (!TryGrid(ent, out var grid) || grid[cell].IsEmpty) return;
        grid.SetIntegrity(cell, integrity, seen: true);
        var ev = new BlockDamagedEvent(cell, integrity);
        EventBus.Raise(ent, ref ev);
    }

    /// <summary>Sets a cell as the server says it is.</summary>
    public void Apply(Entity ent, BlockCell cell, string block, BlockSide facing, bool open, ushort detail = 0)
    {
        if (TryGrid(ent, out var grid)) Change(ent, cell, block.Length == 0 ? Block.Empty : new Block(grid.TypeOf(block), facing, open), detail);
    }

    private void Change(Entity ent, BlockCell cell, Block to, ushort detail = 0)
    {
        var grid = ent.Get<BlockGridComponent>().Grid;
        var before = grid[cell];
        if (before == to && grid.DetailAt(cell) == detail) return;
        grid[cell] = to;
        if (grid.DetailAt(cell) != detail) grid.SetDetail(cell, detail);
        var ev = new BlockChangedEvent(cell, before, to);
        EventBus.Raise(ent, ref ev);
    }

    // ------------------------------------------------------------------ asking

    public bool TryGrid(Entity ent, out BlockGrid grid)
    {
        grid = SkeletonHierarchy.IsAlive(ent) && ent.Has<BlockGridComponent>() ? ent.Get<BlockGridComponent>().Grid : null!;
        return grid != null;
    }

    public static Vector3 ToGrid(in TransformComponent grid, in Vector3D<double> world) =>
        Vector3.Transform((world - grid.Position).ToFloat(), Quaternion.Inverse(grid.Rotation));

    public static Vector3D<double> ToWorld(in TransformComponent grid, Vector3 local) => grid.Position + Vector3.Transform(local, grid.Rotation).ToDouble();

    /// <summary>The first block a world ray hits, and the side of it that was hit.</summary>
    public bool Raycast(Vector3D<double> origin, Vector3 direction, float maxDistance, out Entity grid, out BlockCell cell, out BlockSide side, bool shutDoors = false)
    {
        Entity found = Entity.Null;
        BlockCell at = default;
        Vector3 normal = Vector3.Zero;
        float best = maxDistance;
        Vector3 dir = Vector3.Normalize(direction);
        Core.World.Query(in Grids, (Entity e, ref BlockGridComponent g, ref TransformComponent t) =>
        {
            Vector3 local = Vector3.Transform(dir, Quaternion.Inverse(t.Rotation));
            if (!BlockRay.Cast(g.Grid, Core.Blocks, ToGrid(t, origin), local, best, out float d, out Vector3 n, out var c, shutDoors)) return;
            (best, found, at, normal) = (d, e, c, n);
        });
        (grid, cell, side) = (found, at, BlockSides.Nearest(normal));
        return found != Entity.Null;
    }
}
