using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Atmosphere;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Atmosphere;

/// <summary>
/// The air that a ship or a car moves through, as whoever is aboard feels it: a wind from ahead that gets stronger the faster it goes. A wall, a roof or a
/// windshield aboard keeps it off, and there is none in space or under water, where the water does the same (<see cref="SeaSystem.Into"/>).
/// </summary>
public sealed class AirstreamSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private AirSystem _air = default!;
    [Dependency] private SeaSystem _sea = default!;
    [Dependency] private WindSystem _wind = default!;

    /// <summary>How long (s) the density of the air around a ship is good for.</summary>
    private const float Every = 0.25f;

    private readonly Dictionary<int, float> _density = new();
    private float _waited;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -141; // after the wind

    public override void Update(float deltaTime)
    {
        if ((_waited += deltaTime) < Every) return;
        _waited = 0f;
        _density.Clear();
    }

    /// <summary>What it does to something aboard (m/s^2), in the axes of the ship. Nothing to what isn't aboard anything.</summary>
    /// <param name="velocity">How fast that moves aboard (m/s).</param>
    public Vector3 PushAt(in Vector3D<double> point, Vector3 velocity)
    {
        int slot = _spaces.SlotAt(point), around = _ships.Around(slot);
        if (around < 0 || !_ships.Between(slot, around, out var pose)) return Vector3.Zero;
        Vector3 wind = -Vector3.Transform(_ships.VelocityAt(slot, point), Quaternion.Conjugate(pose.TurnFloat));
        float speed = wind.Length();
        if (speed < _wind.Rules.Least ) return Vector3.Zero;
        float density = DensityOf(slot, pose.Of(_spaces.Map.Middle(slot)));
        if (density <= 0f) return Vector3.Zero;
        if (_ships.HullOf(slot) is not { } hull || Core.WorldQuery is not ShipWorldQuery world
            || world.Inner.RaycastWorld(point, -wind / speed, hull.Half.Length() * 2f, out _)
            || _sea.Into(point, false) is { Over: < 0f }) return Vector3.Zero;
        Vector3 past = wind - velocity;
        return past * (past.Length() * 0.5f * density * _wind.Rules.Ride);
    }

    private float DensityOf(int slot, in Vector3D<double> there)
    {
        if (!_density.TryGetValue(slot, out float density)) _density[slot] = density = _air.AirAt(there).Density;
        return density;
    }
}
