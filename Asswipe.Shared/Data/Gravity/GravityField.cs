using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Atmosphere;
using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Gravity;

/// <summary>
/// Answers what the gravity is somewhere: which way, and how strong in g. Machines win over worlds, and the smaller of two
/// machines or worlds that overlap wins. Where none of them reaches there is only what is felt of a place that moves, such as a ring that spins. Otherwise nothing pulls.
/// </summary>
public sealed class GravityField
{
    private readonly List<GravityPlanet> _planets = [];
    private readonly List<GravityRoom> _rooms = [];

    /// <summary>The spaces there are, each with its own worlds. Without it there is one.</summary>
    public SpaceMap? Spaces;

    /// <summary>What the rest of the sky does to loose things high over the worlds.</summary>
    public IReadOnlyList<GravitySky> Skies = [];

    /// <summary>Replaces everything that pulls.</summary>
    public void Set(IEnumerable<GravityPlanet> planets, IEnumerable<GravityRoom> rooms)
    {
        _planets.Clear();
        _planets.AddRange(planets);
        _rooms.Clear();
        _rooms.AddRange(rooms.OrderByDescending(r => r.Volume));
    }

    /// <summary>The pull, in g.</summary>
    public Vector3 At(in Vector3D<double> at)
    {
        int slot = Spaces?.SlotAt(at) ?? 0;
        var pull = OfWorlds(at, slot);
        if (SkyOver(slot, at) is { } sky) pull += (sky.PullAt(at) / TurningFrame.Gravity).ToFloat();
        return OfRooms(at, pull);
    }

    /// <summary>The pull (g) of the world and the machines of a space on a ship that flies in it. It can be so far out that others lie there.</summary>
    public Vector3 On(int slot, in Vector3D<double> at) => OfWorlds(at, slot) is var pull && (Spaces?.SlotAt(at) ?? 0) == slot ? OfRooms(at, pull) : pull;

    private GravitySky? SkyOver(int slot, in Vector3D<double> at)
    {
        foreach (var sky in Skies) if (sky.Slot == slot && sky.Over(at)) return sky;
        return null;
    }

    private Vector3 OfRooms(in Vector3D<double> at, Vector3 pull)
    {
        foreach (var room in _rooms)
        {
            float share = room.ShareAt(at);
            if (share > 0f) pull = Vector3.Lerp(pull, room.Pull, share);
        }
        return pull;
    }

    /// <summary>The pull (g) on something that already moves: none any more on what falls fast enough because of a ship's engines.</summary>
    public Vector3 At(in Vector3D<double> at, Vector3 velocity)
    {
        Vector3 pull = At(at);
        if (Spaces is null || Spaces.MostSpeed(Spaces.SlotAt(at)) is var most && float.IsInfinity(most) || pull == Vector3.Zero) return pull;
        if (Vector3.Dot(velocity, pull) <= most * pull.Length()) return pull;
        foreach (var room in _rooms) if (room.ShareAt(at) > 0f) return pull;
        return Vector3.Zero;
    }

    /// <summary>A world or a machine pulls here, and not only the way the place moves.</summary>
    public bool Firm(in Vector3D<double> at)
    {
        foreach (var room in _rooms) if (room.ShareAt(at) > 0f && room.Strength != 0f) return true;
        return Spaces?.Moves(Spaces.SlotAt(at)) != true && OfWorlds(at, Spaces?.SlotAt(at) ?? 0) != Vector3.Zero;
    }

    /// <summary>The wind there is.</summary>
    public WindField Wind = WindField.Still;

    /// <summary>What else moves something (m/s^2): the wind, and in a place that turns the push to the side.</summary>
    public Vector3 DriftAt(in Vector3D<double> at, Vector3 velocity) => TurnAt(at, velocity) + Wind.PushAt(at, velocity);

    /// <summary>The push to the side in a place that turns, or high over a world that does. A gravity machine holds against it.</summary>
    private Vector3 TurnAt(in Vector3D<double> at, Vector3 velocity)
    {
        int slot = Spaces?.SlotAt(at) ?? 0;
        Vector3 push = (Spaces?.Drift(slot, velocity) ?? Vector3.Zero) + (SkyOver(slot, at)?.AsideAt(at, velocity.ToDouble()).ToFloat() ?? Vector3.Zero);
        if (push == Vector3.Zero) return Vector3.Zero;
        foreach (var room in _rooms) push *= 1f - room.ShareAt(at);
        return push;
    }

    private Vector3 OfWorlds(in Vector3D<double> at, int slot)
    {
        bool world = false;
        double reach = double.PositiveInfinity, nearest = double.PositiveInfinity;
        Vector3 pull = Vector3.Zero;
        foreach (var planet in _planets)
        {
            if (planet.Slot != slot) continue;
            world = true;
            var toward = planet.Center - at;
            double distance = toward.Length;
            if (distance > planet.Reach || distance < 1e-6 || planet.Reach > reach || planet.Reach == reach && distance >= nearest) continue;
            (reach, nearest) = (planet.Reach, distance);
            pull = (toward / distance * planet.At(distance)).ToFloat();
        }
        return world ? pull : Spaces?.PullAt(slot, at) ?? Vector3.Zero;
    }
}
