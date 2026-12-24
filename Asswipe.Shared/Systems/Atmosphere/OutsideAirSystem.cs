using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Atmosphere;

/// <summary>
/// Tells every block grid on a planet, or aboard a ship or station, what the air outside it is now. Rooms with a hole get that air, and
/// pumps, walls and heat work against it. Anywhere else a grid keeps what its map says.
/// </summary>
public sealed class OutsideAirSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private AirSystem _air = default!;

    private static readonly QueryDescription Grids = new QueryDescription().WithAll<BlockAirComponent, TransformComponent>();

    /// <summary>Seconds between two looks.</summary>
    private const float Every = 0.5f;
    /// <summary>What has to change before anyone is told: kPa and degrees.</summary>
    private const float LeastPressure = 0.1f, LeastWarmth = 0.5f;

    private readonly List<Entity> _scratch = [];
    private float _waited = Every;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -145; // right before the rooms

    public override void Update(float deltaTime)
    {
        if ((_waited += deltaTime) < Every) return;
        _waited = 0f;
        _scratch.Clear();
        Core.World.Query(in Grids, (Entity e) => _scratch.Add(e));
        foreach (var grid in _scratch) Look(grid);
    }

    private void Look(Entity grid)
    {
        var at = grid.Get<TransformComponent>().Position;
        if (_ships.Around(_spaces.SlotAt(at)) < 0 && _air.NearestPlanet(at, out _) == Entity.Null) return;
        Air now = _air.Outdoors(at);
        ref var air = ref grid.Get<BlockAirComponent>();
        bool same = MathF.Abs(now.Pressure - air.OutsidePressure) < LeastPressure && now.IsVacuum == air.OutsidePressure <= 0f
                    && (now.IsVacuum || air.OutsideTemperature is { } was && MathF.Abs(now.Temperature - was) < LeastWarmth);
        if (same) return;
        air.OutsidePressure = now.Pressure;
        air.OutsideTemperature = now.IsVacuum ? null : now.Temperature;
        air.OutsideGases = now.Gases;
        if (grid.Has<AirMapComponent>()) grid.Get<AirMapComponent>().Map.OutsideChanged();
    }
}
