using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Audio;

/// <summary>
/// How the listener has what happens to a ship's hull. Outside, the air carries it from where it is, so in space there is nothing to
/// hear. Aboard the hull itself carries it, air or not, and the wall nearest to it is what one hears.
/// </summary>
public sealed class ShipHearingSystem : EntitySystem
{
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private SoundAirSystem _air = default!;
    [Dependency] private AcousticSurfaceSystem _surfaces = default!;
    [Dependency] private ImpactRulesSystem _impacts = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SpaceSystem _spaces = default!;

    /// <param name="ship">The ship's own space.</param>
    /// <param name="point">Where its hull touches something, in the space around it.</param>
    /// <param name="surface">What it touches; none for bare ground.</param>
    /// <returns>Whether it comes through something solid, and from where.</returns>
    public (bool Aboard, Vector3D<double> At) Hear(int ship, int around, in Vector3D<double> point, Entity surface)
    {
        int here = _spaces.SlotAt(_sound.Listener);
        int struck = SkeletonHierarchy.IsAlive(surface) ? _spaces.SlotOf(surface) : around;
        // Whoever is on what it touches, without the air that would bring the sound, has it from the ground or wall all the same.
        bool aboard = here == ship || here == struck
            && (struck != around || _air.Share(point) <= 0f && (point - _sound.Listener).Length < _impacts.Rules.StruckReach);
        return aboard && _ships.Between(around, here, out var pose) ? (true, Wall(pose.Of(point))) : (aboard, point);
    }

    /// <summary>Where it comes into the room: at the first wall on the way to it.</summary>
    private Vector3D<double> Wall(in Vector3D<double> at)
    {
        Vector3 way = (at - _sound.Listener).ToFloat();
        float far = way.Length();
        if (far < 1e-3f || !_surfaces.Trace(_sound.Listener, way / far, far, out var wall)) return at;
        return _sound.Listener + (way / far * MathF.Max(0f, wall.Distance - _impacts.Rules.WallInset)).ToDouble();
    }
}
