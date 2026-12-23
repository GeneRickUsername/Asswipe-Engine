using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Events.Blocks;
using Asswipe.Shared.Events.Reactions;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Spills;

namespace Asswipe.Shared.Systems.Spills;

/// <summary>
/// Everything that is spilled, on block grids and in the open world. It runs where the world does: on the server, or in
/// single player. Nothing here happens until something is poured.
/// </summary>
public sealed class SpillSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private RoomAirSystem _air = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -139;

    /// <summary>How far (m) into the open a point on a surface is moved to find its cell.</summary>
    private const float Off = 0.05f;

    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BlockGridComponent, TransformComponent>();
    private static readonly QueryDescription Aired = new QueryDescription().WithAll<AirMapComponent, BlockGridComponent>();
    private static readonly QueryDescription Spilled = new QueryDescription().WithAll<SpillMapComponent>();

    private readonly List<Entity> _scratch = new();
    private readonly List<(Entity Grid, ReactionEvent Event)> _ran = new();
    private readonly HashSet<AirZone> _flooded = new();
    private SpillRulesPrototype? _rules;
    private float _flow, _dry, _react;

    public SpillRulesPrototype Rules => _rules ??= Proto.TryIndex<SpillRulesPrototype>(SpillRulesPrototype.DefaultId) ?? new SpillRulesPrototype();

    /// <summary>What is spilled outside every grid; null while nothing is.</summary>
    public SpillMap? Open { get; private set; }

    /// <summary>Every map there is. The grid is <see cref="Entity.Null"/> for the open world.</summary>
    public IEnumerable<(Entity Grid, SpillMap Map)> All()
    {
        var all = new List<(Entity, SpillMap)>();
        if (Open != null) all.Add((Entity.Null, Open));
        Core.World.Query(in Spilled, (Entity e, ref SpillMapComponent c) => all.Add((e, c.Map)));
        return all;
    }

    // ------------------------------------------------------------------ pouring

    /// <summary>Pours a fluid onto a surface at a world point.</summary>
    public SpillPatch? Pour(Vector3D<double> point, Vector3 normal, string fluid, double litres)
    {
        if (!(litres > 0.0) || !double.IsFinite(litres) || Proto.TryIndex<FluidPrototype>(fluid) is not { State: not SubstanceState.Gas }) return null;
        var mix = new GasMix(Core.Substances);
        mix.Add(fluid, litres);
        return Place(point, normal) is { } to ? to.Map.Add(to.Cell, to.At, to.Normal, mix) : null;
    }

    /// <summary>The surface at a world point: on a block grid if there is one, else in the open world. Null inside a block.</summary>
    public SpillPlace? Place(Vector3D<double> point, Vector3 normal)
    {
        normal = normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : Vector3.UnitY;

        // Anywhere on a heap is that heap.
        foreach (var (grid, map) in All())
        {
            var under = point - (normal * Off).ToDouble();
            Vector3 inside = grid != Entity.Null ? BlockGridSystem.ToGrid(grid.Get<TransformComponent>(), under) : under.ToFloat();
            if (map.Heap(inside) is { } heap) return new SpillPlace(map, heap.Cell, new Vector3(inside.X - heap.Cell.X, heap.At.Y, inside.Z - heap.Cell.Z), Vector3.UnitY);
        }

        bool done = false;
        Core.World.Query(in Grids, (Entity e, ref BlockGridComponent g, ref TransformComponent t) =>
        {
            if (done) return;
            Vector3 up = Vector3.Transform(normal, Quaternion.Inverse(t.Rotation)), at = BlockGridSystem.ToGrid(t, point + (normal * Off).ToDouble());
            var cell = BlockCell.At(at);
            var side = BlockSides.Nearest(-up);
            if (!Core.Blocks.HoldsAir(g.Grid, cell) || Core.Blocks.Passage(g.Grid, cell, side) is BlockPassage.Open or BlockPassage.Doorway) return;
            // Right on the block's own surface: what is on one side lies in one plane.
            Vector3 local = at - cell.Corner, plane = side.Normal();
            _scratch.Clear();
            _scratch.Add(e);
            done = true;
            _pouring = (cell, local + plane * (0.5f - Vector3.Dot(local - new Vector3(0.5f), plane)), -plane);
        });
        if (done)
        {
            var (cell, at, up) = _pouring;
            return new SpillPlace(MapOf(_scratch[0]), cell, at, up);
        }
        var into = BlockCell.At(point + (normal * Off).ToDouble());
        Open ??= new SpillMap(new WorldGround(() => Core.WorldQuery, OpenPressure()), Core.Substances, Rules, Fluid);
        return new SpillPlace(Open, into, (point - into.ExactCorner).ToFloat(), normal);
    }

    private (BlockCell Cell, Vector3 At, Vector3 Normal) _pouring;

    private FluidPrototype? Fluid(string id) => Proto.TryIndex<FluidPrototype>(id);

    private double OpenPressure()
    {
        return _spaces.InfoAt(default).AirPressure; // open ground outside the first space has its air too, for now
    }

    private SpillMap MapOf(Entity grid)
    {
        if (grid.Has<SpillMapComponent>()) return grid.Get<SpillMapComponent>().Map;
        var ground = new GridGround(grid.Get<BlockGridComponent>().Grid, Core.Blocks,
            () => grid.Has<AirMapComponent>() ? grid.Get<AirMapComponent>().Map : null,
            () => grid.Has<PatchMapComponent>() ? grid.Get<PatchMapComponent>().Map : null,
            () => grid.Has<BlockAirComponent>() ? grid.Get<BlockAirComponent>().OutsidePressure : _air.Settings.StandardPressure);
        var map = new SpillMap(ground, Core.Substances, Rules, Fluid);
        AddComponent(grid, new SpillMapComponent { Map = map });
        return map;
    }

    /// <summary>Out of a pipe or a reaction: it falls from the middle of the cell.</summary>
    [Event]
    public void OnSpill(Entity<BlockGridComponent> ent, ref SpillEvent ev) => MapOf(ent.Owner).Drop(ev.Cell, new Vector3(0.5f), ev.Litres);

    [Event]
    public void OnBlockChanged(Entity<SpillMapComponent> ent, ref BlockChangedEvent ev) => ent.Comp.Map.Changed(ev.Cell);

    [Event]
    public void OnMapUnloaded(ref MapUnloadedEvent ev) => Open = null;

    [Event]
    public void OnMapLoaded(ref MapLoadedEvent ev) => Open = null;

    /// <summary>Takes everything away.</summary>
    public void Clear()
    {
        Open = null;
        foreach (var (grid, _) in All().ToList()) RemoveComponent<SpillMapComponent>(grid);
    }

    /// <summary>The liquid a world point is under; null when it is in the air.</summary>
    public SpillPatch? Over(Vector3D<double> point)
    {
        SpillPatch? found = Open?.Over(point.ToFloat());
        Core.World.Query(in Spilled, (Entity e, ref SpillMapComponent c) =>
        {
            if (found == null && e.Has<TransformComponent>()) found = c.Map.Over(BlockGridSystem.ToGrid(e.Get<TransformComponent>(), point));
        });
        return found;
    }

    /// <summary>Whether anything but water lies on the floor at a world point.</summary>
    public bool Messy(Vector3D<double> point)
    {
        static bool Dirty(SpillPatch? patch) => patch != null && patch.Holds.Litres.Any(l => l.Key != FluidContainersComponent.Water && l.Value > SpillMap.Least);

        point += Vector3D<double>.UnitY * Off;
        bool found = Dirty(Open?.Lying(BlockCell.At(point)));
        Core.World.Query(in Spilled, (Entity e, ref SpillMapComponent c) =>
        {
            if (!found && e.Has<TransformComponent>()) found = Dirty(c.Map.Lying(BlockCell.At(BlockGridSystem.ToGrid(e.Get<TransformComponent>(), point))));
        });
        return found;
    }

    // ------------------------------------------------------------------ stepping

    public override void Update(float deltaTime)
    {
        var all = All().ToList();
        for (_flow = MathF.Min(_flow + deltaTime, 1f); _flow >= Rules.FlowSeconds; _flow -= MathF.Max(Rules.FlowSeconds, 0.01f))
        {
            bool moved = false;
            foreach (var (_, map) in all) moved |= map.Step();
            if (moved) Squeeze(all);
        }
        float reacts = MathF.Max(_air.Settings.ReactionSeconds, 0.01f), dries = MathF.Max(Rules.DrySeconds, 0.05f);
        for (_react = MathF.Min(_react + deltaTime, 2f); _react >= reacts; _react -= reacts) foreach (var (grid, map) in all) React(grid, map, reacts);
        for (_dry = MathF.Min(_dry + deltaTime, 4f); _dry >= dries; _dry -= dries)
        {
            foreach (var (_, map) in all) Drying.Step(map, Core.Substances, Fluid, _air.Settings.StandardPressure, dries);
            Condense();
        }
    }

    /// <summary>Liquid takes the place of air.</summary>
    private void Squeeze(List<(Entity Grid, SpillMap Map)> all)
    {
        foreach (var zone in _flooded) zone.Flooded = 0.0;
        _flooded.Clear();
        foreach (var (_, map) in all)
            foreach (var patch in map.Patches)
                if (map.Ground.ZoneAt(patch.Cell) is { } zone)
                {
                    zone.Flooded += patch.Holds.Total / SpillMap.LitresPerCell;
                    _flooded.Add(zone);
                }
    }

    private void React(Entity grid, SpillMap map, float seconds)
    {
        double standard = _air.Settings.StandardPressure;
        _ran.Clear();
        foreach (var patch in map.Patches.ToList())
        {
            var mix = new ReactivePatch(patch, map.Ground.ZoneAt(patch.Cell), map.Ground.OutsidePressure, Core.Substances, standard);
            bool any = false;
            Reactor.Step(mix, patch.Reacting, Core.Reactions, standard, seconds, (reaction, _) =>
            {
                any = true;
                _ran.Add((grid, new ReactionEvent(patch.Cell, reaction.Kind.ID, seconds, (float)mix.Temperature, (float)mix.Pressure)));
            });
            if (any) map.Touch(patch);
        }
        foreach (var (on, ev) in _ran)
        {
            var raised = ev;
            if (on != Entity.Null) EventBus.Raise(on, ref raised);
        }
    }

    private void Condense()
    {
        _scratch.Clear();
        Core.World.Query(in Aired, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
            foreach (var zone in e.Get<AirMapComponent>().Map.Zones)
                if (Drying.TooDamp(zone, Core.Substances, _air.Settings.StandardPressure)) Drying.Condense(MapOf(e), zone, Core.Substances, _air.Settings.StandardPressure);
    }
}
