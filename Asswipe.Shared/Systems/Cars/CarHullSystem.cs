using Arch.Core.Extensions;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Cars;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Cars;

/// <summary>What a car hits takes integrity from its blocks, until they break. Only whoever decides runs this. Runs before <see cref="CarDriveSystem"/> moves the cars again.</summary>
public sealed class CarHullSystem : EntitySystem
{
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private CarSpaceSystem _cars = default!;
    [Dependency] private CarTankSystem _tanks = default!;
    [Dependency] private BlockGridSystem _blocks = default!;

    private static readonly QueryDescription Cars = new QueryDescription().WithAll<CarComponent, CarStateComponent, ShipComponent>();
    private readonly List<Entity> _scratch = [];
    private readonly Dictionary<(Entity Grid, BlockCell Cell), BoltStrain> _strains = new();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -197;

    public override void Update(float deltaTime)
    {
        if (deltaTime <= 0f) return;
        _scratch.Clear();
        Core.World.Query(in Cars, (Entity e) => { if (_ships.Decides(e)) _scratch.Add(e); });
        if (_scratch.Count == 0) { _strains.Clear(); return; }
        var rules = _tanks.Rules;
        foreach (var car in _scratch)
        {
            if (_cars.BuildOf(car) is not { } build) continue;
            var grid = car.Get<CarComponent>().Grid;
            var struck = build.Body.Struck;
            foreach (var cell in struck.Keys) _strains.TryAdd((grid, cell), default);
            foreach (var (key, strain) in _strains.Where(s => s.Key.Grid == grid).ToList())
            {
                var next = strain.Step(struck.GetValueOrDefault(key.Cell).Length(), deltaTime, rules.BoltGives, rules.BlockHolds, rules.BlockBreaks, out float harm);
                if (next.Force < 1f) _strains.Remove(key); else _strains[key] = next;
                if (harm > 0f && _blocks.TryGrid(grid, out var blocks)) _blocks.Damage(grid, key.Cell, (float)blocks.IntegrityAt(key.Cell) - harm, rules.TellStep);
            }
            struck.Clear(); // a car at rest takes no steps
        }
        foreach (var gone in _strains.Keys.Where(k => !k.Grid.IsAlive()).ToList()) _strains.Remove(gone);
    }
}
