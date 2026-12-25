using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Spills;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Cars;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Spills;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>
/// Keeps a <see cref="CarTankComponent"/> in every fuel tank block, which holds what is in it, and gives engines what they burn.
/// What is in a tank that goes away runs out. Only whoever decides makes and empties them.
/// </summary>
public sealed class CarTankSystem : EntitySystem
{
    [Dependency] private MapSystem _maps = default!;
    [Dependency] private SpillSystem _spills = default!;

    private static readonly QueryDescription Tanks = new QueryDescription().WithAll<CarTankComponent, FluidVesselComponent, TransformComponent>();
    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BlockGridComponent, TransformComponent>();

    /// <summary>Seconds between two looks for new tanks, and the litres an engine uses before anyone is told.</summary>
    private const float Every = 0.5f, Told = 0.05f;

    private readonly List<Entity> _scratch = [];
    private readonly Dictionary<Entity, double> _told = new();
    private CarRulesPrototype? _rules;
    private float _waited = Every;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -143;

    public CarRulesPrototype Rules => _rules ??= Proto.TryIndex<CarRulesPrototype>(CarRulesPrototype.DefaultId) ?? new CarRulesPrototype();

    public override void Update(float deltaTime)
    {
        if ((_waited += deltaTime) < Every) return;
        _waited = 0f;
        _scratch.Clear();
        Core.World.Query(in Tanks, (Entity e) => { if (Decides(e)) _scratch.Add(e); });
        foreach (var e in _scratch) if (Block(e.Get<CarTankComponent>()) == null) Empty(e);
        foreach (var gone in _told.Keys.Where(e => !e.IsAlive()).ToList()) _told.Remove(gone);

        _scratch.Clear();
        Core.World.Query(in Grids, (Entity e, ref BlockGridComponent g) =>
        {
            if (Decides(e) && g.Grid.Palette.Any(id => Core.Blocks.Find(id) is { Part: CarPart.Tank })) _scratch.Add(e);
        });
        foreach (var grid in _scratch) Fill(grid);
    }

    private bool Decides(Entity e) => Core.IsServer || !e.Has<ReplicatedTag>();

    private BlockCell? Block(in CarTankComponent tank)
    {
        var cell = new BlockCell(tank.X, tank.Y, tank.Z);
        return SkeletonHierarchy.IsAlive(tank.Grid) && tank.Grid.Has<BlockGridComponent>() && CarLayout.PartOf(tank.Grid.Get<BlockGridComponent>().Grid, Core.Blocks, cell) == CarPart.Tank ? cell : null;
    }

    private void Fill(Entity grid)
    {
        var have = Of(grid).ToDictionary(e => Block(e.Get<CarTankComponent>())!.Value);
        var stands = grid.Get<TransformComponent>();
        double comes = grid.Has<FuelledComponent>() ? grid.Get<FuelledComponent>().Litres : 0.0;
        foreach (var cell in CarLayout.Tanks(grid.Get<BlockGridComponent>().Grid, Core.Blocks))
        {
            if (have.ContainsKey(cell)) continue;
            var made = Proto.SpawnFromPrototype(Rules.Tank);
            if (!SkeletonHierarchy.IsAlive(made) || !made.Has<CarTankComponent>()) return;
            made.Get<CarTankComponent>() = new CarTankComponent { Grid = grid, X = cell.X, Y = cell.Y, Z = cell.Z };
            ref var t = ref made.Get<TransformComponent>();
            (t.Position, t.Rotation) = (BlockGridSystem.ToWorld(stands, cell.Center), stands.Rotation);
            t.WorldMatrix = t.LocalMatrix;
            if (comes > 0.0 && made.Has<FluidVesselComponent>())
            {
                ref var vessel = ref made.Get<FluidVesselComponent>();
                vessel.Litres = new Dictionary<string, double>(StringComparer.Ordinal) { [Rules.Fuel] = Math.Min(comes, vessel.Capacity) };
            }
            _maps.Adopt(made, with: grid);
            _maps.EntitySpawned?.Invoke(made);
        }
        if (comes > 0.0) RemoveComponent<FuelledComponent>(grid);
    }

    private void Empty(Entity tank)
    {
        var (at, down) = (tank.Get<TransformComponent>().Position, Vector3.Transform(-Vector3.UnitY, tank.Get<TransformComponent>().Rotation));
        foreach (var (fluid, litres) in tank.Get<FluidVesselComponent>().Litres ?? [])
            if (Core.WorldQuery is { } world && world.RaycastWorld(at, down, 3f, out var floor)) _spills.Pour(at + (down * floor.Distance).ToDouble(), floor.Normal, fluid, litres);
        DespawnEntity(tank);
    }

    /// <summary>What the tanks of a grid hold.</summary>
    public List<Entity> Of(Entity grid)
    {
        var found = new List<Entity>();
        Core.World.Query(in Tanks, (Entity e, ref CarTankComponent tank) => { if (tank.Grid == grid && Block(tank) != null) found.Add(e); });
        return found;
    }

    /// <summary>What is in the tank in a cell, or <see cref="Entity.Null"/>.</summary>
    public Entity At(Entity grid, BlockCell cell) => Of(grid).FirstOrDefault(e => Block(e.Get<CarTankComponent>()) == cell, Entity.Null);

    /// <summary>Litres of fuel in the tanks of a grid, and how many they could hold.</summary>
    public (double Litres, double Room) FuelIn(Entity grid)
    {
        double litres = 0.0, room = 0.0;
        foreach (var tank in Of(grid))
        {
            var vessel = tank.Get<FluidVesselComponent>();
            litres += vessel.Litres?.GetValueOrDefault(Rules.Fuel) ?? 0.0;
            room += vessel.Capacity;
        }
        return (litres, room);
    }

    /// <summary>An engine takes its fuel, from the first tank that has any.</summary>
    public void Burn(Entity grid, double litres)
    {
        foreach (var tank in Of(grid))
        {
            var vessel = tank.Get<FluidVesselComponent>();
            double has = vessel.Litres?.GetValueOrDefault(Rules.Fuel) ?? 0.0;
            if (litres <= 0.0) return;
            if (has <= 0.0) continue;
            var left = new Dictionary<string, double>(vessel.Litres!, StringComparer.Ordinal);
            double takes = Math.Min(has, litres);
            litres -= takes;
            if (has - takes > 1e-6) left[Rules.Fuel] = has - takes; else left.Remove(Rules.Fuel);
            vessel.Litres = left;
            tank.Set(vessel);
            if (Math.Abs(_told.GetValueOrDefault(tank, double.MaxValue) - (has - takes)) < Told && left.ContainsKey(Rules.Fuel)) continue;
            _told[tank] = has - takes;
            DirtyReliable<FluidVesselComponent>(tank);
        }
    }
}
