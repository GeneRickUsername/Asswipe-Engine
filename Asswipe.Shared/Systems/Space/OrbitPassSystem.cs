using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Systems.Space;

/// <summary>
/// Hands ships, stations and satellites over when they come so near another body that it does the pulling: their orbit goes round
/// that one from then on, and they fly in the space its ground lies in. Where they are and how fast they go stays the same.
/// </summary>
public sealed class OrbitPassSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private RailsSystem _rails = default!;
    [Dependency] private SolarBodySystem _bodies = default!;

    private static readonly QueryDescription Flying = new QueryDescription().WithAll<ShipComponent, SpaceComponent>().WithNone<MooredComponent>();
    private readonly List<Entity> _scratch = [];
    /// <summary>Bodies whose ground didn't open. They aren't tried again on this map.</summary>
    private readonly HashSet<string> _closed = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -192; // once the ships have moved, and wrote down their orbits

    [Event]
    public void OnMapUnloaded(ref MapUnloadedEvent ev) => _closed.Clear();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Flying, (Entity e) => _scratch.Add(e));
        bool passed = false;
        foreach (var e in _scratch) if (_ships.Decides(e)) passed |= Pass(e);
        if (passed) _ships.Look();
    }

    private bool Pass(Entity e)
    {
        bool railed = e.Has<RailsComponent>() && !e.Get<RailsComponent>().Left;
        var rails = railed ? e.Get<RailsComponent>() : default;
        // Moons go their own way, and a station that only spins is held where it is.
        if (railed ? !rails.Orbits : e.Has<SpinComponent>()) return false;
        var ship = e.Get<ShipComponent>();
        if (!_bodies.TryPlanet(ship.Around, out string home, out _)) return false;
        var motion = railed ? _rails.MotionOf(rails, ship.Around, RailsSystem.SpinOf(e), real: true) ?? ship.Motion : ship.Motion;
        if (!_rails.TryRow(ship.Around, motion, out var row, railed ? rails.Body : home)) return false;

        bool other = railed && row.Body != rails.Body;
        if (other)
        {
            // What would hit the ground there, or is a ship, flies on step by step.
            row.Coasts = rails.Coasts;
            row.Left = rails.Coasts || !e.Has<SpinComponent>() && !_bodies.Clears(row);
            e.Get<RailsComponent>() = row;
            DirtyReliable<RailsComponent>(e);
        }
        int around = SpaceOf(row.Body);
        if (around == ship.Around || _rails.Carry(motion, ship.Around, around) is not { } carried)
        {
            if (other) _ships.Carry(e, ship.Around, motion);
            return other;
        }
        _ships.Carry(e, around, carried);
        return true;
    }

    /// <summary>The space with the ground of a body, or of what that goes round when it has none.</summary>
    private int SpaceOf(string body)
    {
        if (!_bodies.TrySky(out var system, out _, out _)) return 0;
        for (int i = system.IndexOf(body); i >= 0; i = system.Around(i))
        {
            string id = system.Bodies[i].Id;
            if (_bodies.PlanetOf(id) is var there && there != Entity.Null) return _spaces.SlotOf(there);
            if (_closed.Contains(id) || _bodies.MarkerOf(id) == Entity.Null) continue;
            if (_bodies.Open(id) is >= 0 and var slot) return slot;
            _closed.Add(id);
        }
        return 0;
    }
}
