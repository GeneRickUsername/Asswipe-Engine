using Arch.Core.Extensions;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Blocks;
using Asswipe.Shared.Data.Blocks;

namespace Asswipe.Shared.Systems.Blocks;

/// <summary>Warms and cools the blocks of every grid with air, and damages those the pressure is too much for.</summary>
public sealed class PatchSystem : EntitySystem
{
    [Dependency] private RoomAirSystem _air = default!;
    [Dependency] private BlockGridSystem _blocks = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -143; // after the rooms' air, before the pipes in the blocks

    private static readonly QueryDescription Unmapped = new QueryDescription().WithAll<BlockGridComponent, AirMapComponent>().WithNone<PatchMapComponent>();
    private static readonly QueryDescription Mapped = new QueryDescription().WithAll<BlockGridComponent, AirMapComponent, BlockAirComponent, PatchMapComponent>();

    private readonly List<Entity> _scratch = new();
    private readonly List<(BlockCell Cell, double Integrity)> _hurt = new();
    private BlockRulesPrototype? _rules;

    public BlockRulesPrototype Rules => _rules ??= Proto.TryIndex<BlockRulesPrototype>(BlockRulesPrototype.DefaultId) ?? new BlockRulesPrototype();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Unmapped, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
            AddComponent(e, new PatchMapComponent
            {
                Map = new PatchMap(e.Get<BlockGridComponent>().Grid, Core.Blocks, e.Get<AirMapComponent>().Map, _air.Settings.Temperature, Rules.SharesHeatWithin),
            });

        float step = MathF.Max(_air.Settings.StepSeconds, 0.01f), heatStep = MathF.Max(_air.Settings.HeatSeconds, step);
        _scratch.Clear();
        Core.World.Query(in Mapped, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            var (grid, air) = (e.Get<BlockGridComponent>().Grid, e.Get<AirMapComponent>().Map);
            var outside = _air.Around(e.Get<BlockAirComponent>());
            ref var patches = ref e.Get<PatchMapComponent>();
            var map = patches.Map;
            map.Refresh();

            int steps = 0, heatSteps = 0;
            for (patches.Waiting += deltaTime; patches.Waiting >= step; patches.Waiting -= step) steps++;
            for (patches.HeatWaiting += deltaTime; patches.HeatWaiting >= heatStep; patches.HeatWaiting -= heatStep) heatSteps++;
            for (; heatSteps > 0; heatSteps--) PatchHeat.Step(map, air, _air.Settings, Rules, outside, heatStep);
            for (; steps > 0; steps--)
            {
                _hurt.Clear();
                BlockStress.Step(map, grid, air, _air.Settings, Rules, outside, step, (cell, integrity) => _hurt.Add((cell, integrity)));
                foreach (var (cell, integrity) in _hurt) _blocks.Damage(e, cell, (float)integrity, Rules.TellStep);
                map.Refresh();
            }
        }
    }
}
