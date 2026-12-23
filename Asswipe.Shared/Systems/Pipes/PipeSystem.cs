using Arch.Core.Extensions;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Pipes;
using Asswipe.Shared.Events.Blocks;
using Asswipe.Shared.Events.Pipes;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Pipes;
using Asswipe.Shared.Components.Power;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Pipes;

namespace Asswipe.Shared.Systems.Pipes;

/// <summary>Builds pipes from their layouts, changes them, and runs their nets where the air is run. Changes raise <see cref="PipeChangedEvent"/>.</summary>
public sealed class PipeSystem : EntitySystem
{
    [Dependency] private RoomAirSystem _air = default!;
    [Dependency] private PatchSystem _patches = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -142; // after the air and the blocks around them

    private static readonly QueryDescription Unbuilt = new QueryDescription().WithAll<PipeLayoutComponent, BlockGridComponent>().WithNone<PipeGridComponent>();
    private static readonly QueryDescription Unmapped = new QueryDescription().WithAll<PipeGridComponent, AirMapComponent>().WithNone<PipeMapComponent>();
    private static readonly QueryDescription Mapped = new QueryDescription().WithAll<PipeMapComponent, BlockGridComponent, AirMapComponent, BlockAirComponent>();

    private readonly List<Entity> _scratch = new();
    private readonly HashSet<PipePart> _burst = new();

    public PipePartPrototype? Find(string id) => Proto.TryIndex<PipePartPrototype>(id);

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Unbuilt, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch) AddComponent(e, new PipeGridComponent { Grid = Build(e.Get<PipeLayoutComponent>()) });

        _scratch.Clear();
        Core.World.Query(in Unmapped, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            var map = new PipeMap(e.Get<PipeGridComponent>().Grid, Find, Core.Substances);
            // Pipes that were always there are full of the air of a room they are in, without taking any.
            foreach (var net in map.Nets)
                if (net.Parts.Select(p => e.Get<AirMapComponent>().Map.ZoneAt(p.Cell)).FirstOrDefault(z => z != null) is { } zone)
                {
                    net.Gas.Add(zone.Gas, net.CubicMetres / zone.Room);
                    net.EvenOut();
                }
            if (e.Has<PipeLayoutComponent>()) Fill(map, e.Get<PipeGridComponent>().Grid, e.Get<PipeLayoutComponent>());
            AddComponent(e, new PipeMapComponent { Map = map });
            AddComponent(e, new ShipPowerComponent());
        }

        _scratch.Clear();
        Core.World.Query(in Mapped, (Entity e) => _scratch.Add(e));
        float step = MathF.Max(_air.Settings.StepSeconds, 0.01f), heatStep = MathF.Max(_air.Settings.HeatSeconds, step);
        foreach (var e in _scratch)
        {
            ref var pipes = ref e.Get<PipeMapComponent>();
            var (blocks, air) = (e.Get<BlockGridComponent>().Grid, e.Get<AirMapComponent>().Map);
            var outside = _air.Around(e.Get<BlockAirComponent>());
            var patches = e.Has<PatchMapComponent>() ? e.Get<PatchMapComponent>().Map : null;
            _burst.Clear();
            for (pipes.Waiting += deltaTime; pipes.Waiting >= step; pipes.Waiting -= step)
            {
                PipeFlow.Step(pipes.Map, blocks, Core.Blocks, air, _air.Settings, outside.Air, step, (cell, litres) => Spill(e, cell, litres));
                PipeStress.Step(pipes.Map, air, _air.Settings, _patches.Rules, outside, step, part => _burst.Add(part));
            }
            for (pipes.HeatWaiting += deltaTime; pipes.HeatWaiting >= heatStep; pipes.HeatWaiting -= heatStep)
            {
                PipeHeat.Step(pipes.Map, blocks, Core.Blocks, air, patches, _air.Settings, _patches.Rules, outside, heatStep);
                ref var power = ref e.Get<ShipPowerComponent>();
                power.CouldMake = (float)HeatPower.Step(pipes.Map, power.Wanted, heatStep);
            }
            foreach (var part in _burst) Break(e, part.Cell, part.Carries);
        }
    }

    public PipeGrid Build(PipeLayoutComponent layout)
    {
        var grid = new PipeGrid();
        foreach (var run in layout.Runs)
        {
            if (run.Part.Id is not { } id || Find(id) is not { } kind) { LogWarning($"Pipe layout: unknown part '{run.Part}'."); continue; }
            if (CellsOf(run) is not { } cells) { LogWarning($"Pipe layout: '{id}' needs from and to in one straight line."); continue; }
            for (int i = 0; i < cells.Count; i++)
            {
                byte sides = BlockSides.All;
                if (i > 0 && i < cells.Count - 1) sides = SideTo(cells[i], cells[i - 1]).Bit();
                foreach (var part in grid.Place(cells[i], kind, run.Facing, Find, sides).Take(1)) part.On = run.On;
            }
        }
        return grid;
    }

    private static void Fill(PipeMap map, PipeGrid grid, PipeLayoutComponent layout)
    {
        foreach (var run in layout.Runs)
            if (run.Holds.Count > 0 && CellsOf(run) is { } cells)
                foreach (var part in grid.Parts.Where(p => p.Cell == cells[0] && p.Part == run.Part.Id))
                    foreach (var (id, litres) in run.Holds) map.NetOf(part)?.Add(id, litres);
    }

    /// <summary>A new part is full of the air around it. In a solid block or in vacuum it starts empty.</summary>
    private static void TakeAir(PipeMap map, PipePart part, AirMap air)
    {
        if (map.NetOf(part) is not { } net || air.ZoneAt(part.Cell) is not { } zone) return;
        net.Gas.Add(zone.Gas.Take(map.VolumeOf(part) / (zone.Room * GasMix.LitresPerCubicMetre)));
        net.EvenOut();
    }

    private static List<BlockCell>? CellsOf(PipeRun run)
    {
        if (run.From.Count != 3 || run.To.Count is not (0 or 3)) return null;
        var at = new BlockCell(run.From[0], run.From[1], run.From[2]);
        var to = run.To.Count == 0 ? at : new BlockCell(run.To[0], run.To[1], run.To[2]);
        if ((at.X != to.X ? 1 : 0) + (at.Y != to.Y ? 1 : 0) + (at.Z != to.Z ? 1 : 0) > 1) return null;
        var cells = new List<BlockCell> { at };
        while (at != to) cells.Add(at = at.Next(SideTo(at, to)));
        return cells;
    }

    private static BlockSide SideTo(BlockCell from, BlockCell to) => BlockSides.Nearest(to.Corner - from.Corner);

    // ------------------------------------------------------------------ changing

    /// <summary>Puts a part in a cell and joins it to what is beside it. False when there is one already or no such part.</summary>
    public bool Place(Entity ent, BlockCell cell, string part, BlockSide facing)
    {
        if (!SkeletonHierarchy.IsAlive(ent) || !ent.Has<BlockGridComponent>() || Find(part) is not { } kind) return false;
        var changed = GridOf(ent).Place(cell, kind, facing, Find);
        if (changed.Count == 0) return false;
        Changed(ent, changed, null);
        if (ent.Has<PipeMapComponent>() && ent.Has<AirMapComponent>()) TakeAir(ent.Get<PipeMapComponent>().Map, changed[0], ent.Get<AirMapComponent>().Map);
        return true;
    }

    /// <summary>Takes a part away. What was in it comes out, and the pipes it joined are left open.</summary>
    public bool Break(Entity ent, BlockCell cell, SubstanceState carries)
    {
        if (!SkeletonHierarchy.IsAlive(ent) || !ent.Has<PipeGridComponent>()) return false;
        var grid = GridOf(ent);
        if (grid.At(cell, carries) is not { } part) return false;
        var beside = Beside(grid, part);
        grid.Remove(cell, carries);
        Changed(ent, beside, part);
        return true;
    }

    /// <summary>Turns a valve, pump or vent on or off. The nets stay as they are.</summary>
    public bool Switch(Entity ent, BlockCell cell, SubstanceState carries, bool on)
    {
        if (!SkeletonHierarchy.IsAlive(ent) || !ent.Has<PipeGridComponent>() || GridOf(ent).At(cell, carries) is not { } part || part.On == on) return false;
        part.On = on;
        Tell(ent, part, gone: false);
        return true;
    }

    /// <summary>Sets a part as the server says it is; without <paramref name="gone"/> it replaces what is there.</summary>
    public void Apply(Entity ent, PipePart part, bool gone)
    {
        if (!SkeletonHierarchy.IsAlive(ent)) return;
        if (gone) GridOf(ent).Remove(part.Cell, part.Carries);
        else GridOf(ent).Set(part);
    }

    public PipeGrid GridOf(Entity ent)
    {
        if (!ent.Has<PipeGridComponent>()) AddComponent(ent, new PipeGridComponent());
        return ent.Get<PipeGridComponent>().Grid;
    }

    private static List<PipePart> Beside(PipeGrid grid, PipePart part) =>
        Enumerable.Range(0, BlockSides.Count).Select(s => grid.Joined(part, (BlockSide)s)).OfType<PipePart>().ToList();

    private void Changed(Entity ent, List<PipePart> parts, PipePart? removed)
    {
        if (ent.Has<PipeMapComponent>())
        {
            var (gas, rest) = ent.Get<PipeMapComponent>().Map.Changed(parts, removed);
            if (removed != null) Release(ent, removed.Cell, gas, rest);
        }
        foreach (var part in parts) Tell(ent, part, gone: false);
        if (removed != null) Tell(ent, removed, gone: true);
    }

    private static void Tell(Entity ent, PipePart part, bool gone)
    {
        var ev = new PipeChangedEvent(part, gone);
        EventBus.Raise(ent, ref ev);
    }

    /// <summary>What was in a broken part comes out into its cell, or beside the solid block it was in.</summary>
    private void Release(Entity ent, BlockCell cell, GasMix gas, GasMix rest)
    {
        var into = Enumerable.Range(0, BlockSides.Count).Select(s => PipeFlow.OpensInto(ent.Get<BlockGridComponent>().Grid, Core.Blocks, cell, (BlockSide)s))
            .FirstOrDefault(c => c != null) ?? cell;
        if (ent.Has<AirMapComponent>()) ent.Get<AirMapComponent>().Map.ZoneAt(into)?.Gas.Add(gas);
        if (rest.Total > 0.0) Spill(ent, into, rest);
    }

    private static void Spill(Entity ent, BlockCell cell, GasMix litres)
    {
        var ev = new SpillEvent(cell, litres);
        EventBus.Raise(ent, ref ev);
    }
}
