using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Craft;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Atmosphere;

/// <summary>
/// Equalizes unsealed continuous hollow craft compartments (<see cref="CompartmentVolumeComponent"/>) with ambient
/// planet/station outside atmosphere whenever hatches or open hull sectors are unsealed.
/// </summary>
public sealed class OutsideAirSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private AirSystem _air = default!;

    private static readonly QueryDescription Compartments = new QueryDescription().WithAll<CompartmentVolumeComponent, TransformComponent>();

    private const float Every = 0.5f;
    private readonly List<Entity> _scratch = [];
    private float _waited = Every;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -145;

    public override void Update(float deltaTime)
    {
        if ((_waited += deltaTime) < Every) return;
        _waited = 0f;
        _scratch.Clear();
        Core.World.Query(in Compartments, (Entity e) => _scratch.Add(e));
        foreach (var craft in _scratch)
        {
            if (!craft.IsAlive()) continue;
            var at = craft.Get<TransformComponent>().Position;
            if (_ships.Around(_spaces.SlotAt(at)) < 0 && _air.NearestPlanet(at, out _) == Entity.Null) continue;
            Air now = _air.Outdoors(at);
            ref var comp = ref craft.Get<CompartmentVolumeComponent>();
            if (!comp.IsAirtight)
                comp.PressureKpa = float.Lerp(comp.PressureKpa, now.Pressure, 0.25f);
        }
    }
}
