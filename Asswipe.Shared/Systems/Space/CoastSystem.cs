using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems.Space;

/// <summary>
/// Writes down the orbit of a ship once nothing has pushed it for a while. From then on that says where it is at any time
/// (<see cref="RailsSystem"/>), until its engines run or it touches something. One that would come down flies on step by step.
/// </summary>
public sealed class CoastSystem : EntitySystem
{
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private RailsSystem _rails = default!;
    [Dependency] private SolarBodySystem _bodies = default!;

    private static readonly QueryDescription Flying = new QueryDescription().WithAll<ShipComponent, SpaceComponent>().WithNone<SpinComponent, MooredComponent>();

    private readonly List<Entity> _scratch = [];
    private readonly Dictionary<int, float> _waited = new();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -193; // once the ships have moved

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Flying, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            if (!_ships.Decides(e) || e.Has<RailsComponent>() && !e.Get<RailsComponent>().Left) continue;
            int slot = e.Get<SpaceComponent>().Slot;
            var ship = e.Get<ShipComponent>();
            bool free = ship.Felt == Vector3.Zero && ship.Turning == Vector3.Zero && _ships.Asked.GetValueOrDefault(slot) == default;
            float waited = _waited[slot] = free ? _waited.GetValueOrDefault(slot) + deltaTime : 0f;
            if (waited < _ships.Rules.Coast) continue;
            _waited[slot] = 0f;
            if (!_rails.TryRow(ship.Around, ship.Motion, out var row) || !Clears(row)) continue;
            row.Coasts = true;
            if (e.Has<RailsComponent>())
            {
                e.Get<RailsComponent>() = row;
                DirtyReliable<RailsComponent>(e);
            }
            else AddComponent(e, row);
        }
    }

    /// <summary>It never gets as low as the highest ground.</summary>
    private bool Clears(in RailsComponent row)
    {
        var body = _bodies.PlanetOf(row.Body);
        return body != Entity.Null && body.Get<PlanetComponent>() is var planet && row.Orbit.Range.Low > planet.Radius + planet.MaxElevationInMeters;
    }
}
