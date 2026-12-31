using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Space;

/// <summary>Knows what is in the sky of the map, from the clock everyone shares.</summary>
public sealed class SolarSystemSystem : EntitySystem
{
    private readonly Dictionary<string, SolarSystem?> _systems = new();

    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    /// <summary>The settings entity of the space at a point, when it says where it lies.</summary>
    public Entity Place(in Vector3D<double> at) => PlaceOf(_spaces.SlotAt(at));

    public Entity PlaceOf(int slot) => _spaces.EntityOf(slot) is var space && space != Entity.Null && space.Has<SkyPlaceComponent>() ? space : Entity.Null;

    /// <summary>
    /// Where a point of any space is around a planet, up through the ships it is in. False when none of them says where it lies.
    /// </summary>
    /// <param name="time">In the sky of the map that does (s).</param>
    public bool TryLevels(in Vector3D<double> point, out SolarSystem system, out BodyPlace place, out double time)
    {
        (system, place, time) = (null!, default, 0.0);
        int slot = _spaces.SlotAt(point), under = slot;
        while (PlaceOf(under) == Entity.Null && _ships.Around(under) is >= 0 and var around) under = around;
        var lies = PlaceOf(under);
        if (lies == Entity.Null || !_ships.Between(slot, under, out var pose)) return false;
        var sky = lies.Get<SkyPlaceComponent>();
        if (Find(sky) is not { } found || found.IndexOf(sky.Body) is var body && body < 0) return false;
        (system, time) = (found, TimeOf(sky));
        place = found.PlaceOn(body, sky.Latitude, sky.Longitude, sky.Height, pose.Of(point) - _spaces.Map.Middle(under));
        return true;
    }

    /// <summary>The time in a map's sky (s).</summary>
    public double TimeOf(in SkyPlaceComponent place) => place.Hours * 3600.0 + Core.NetworkMessageManager.Clock.Now.TotalSeconds * place.Speed;

    /// <summary>Moves a map's sky to a time (s) from now on.</summary>
    public void SetTime(ref SkyPlaceComponent place, double time) => place.Hours += (time - TimeOf(place)) / 3600.0;

    // The editor replaces the list on each edit. Never mutate the shared prototype's orbits.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<SkyOrbit>, SolarSystem> _custom = new();

    public SolarSystem? Find(in SkyPlaceComponent sky)
    {
        if (sky.Orbits is not { Count: > 0 } states) return Find(sky.System);
        if (_custom.TryGetValue(states, out var cached)) return cached;
        if (Proto.TryIndex<SolarSystemPrototype>(sky.System) is not { } prototype) return null;
        return _custom.GetValue(states, list => new SolarSystem(prototype, list));
    }

    public SolarSystem? Find(string id)
    {
        if (_systems.TryGetValue(id, out var known)) return known;
        return _systems[id] = Proto.TryIndex<SolarSystemPrototype>(id) is { } from ? new SolarSystem(from) : null;
    }

    /// <summary>The turn from the map's axes to those of the stars.</summary>
    public System.Numerics.Quaternion Stars(in SkyPlaceComponent place, double time)
    {
        if (Find(place) is not { } system || system.IndexOf(place.Body) is var home && home < 0) return System.Numerics.Quaternion.Identity;
        var q = system.Standing(home, place.Latitude, place.Longitude, time);
        return new System.Numerics.Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);
    }

    /// <summary>Everything as it stands around the map, the body it lies on included.</summary>
    public List<SkySight> Seen(in SkyPlaceComponent place, double time)
    {
        if (Find(place) is not { } system || system.IndexOf(place.Body) is var home && home < 0) return [];
        var toSystem = system.Standing(home, place.Latitude, place.Longitude, time);
        var toMap = Quaternion<double>.Conjugate(toSystem);
        var middle = -Vector3D<double>.UnitY * (system.Bodies[home].Radius * 1000.0 + place.Height);
        return SeenFrom(system, home, time, toMap, middle, place.Height <= 0);
    }

    public List<SkySight> SeenFrom(SolarSystem system, int home, double time, Quaternion<double> toMap,
        Vector3D<double> middleFromEye, bool hideGround)
    {
        var seen = new List<SkySight>();
        for (int i = 0; i < system.Bodies.Count; i++)
        {
            var toward = middleFromEye + Vector3D.Transform(system.Between(home, i, time), toMap);
            double distance = toward.Length;
            var turned = Quaternion<double>.Normalize(toMap * system.Turned(i, time));
            seen.Add(new SkySight(system.Bodies[i], distance > 0 ? (toward / distance).ToFloat() : System.Numerics.Vector3.UnitY, Math.Max(distance, 1e-6), new System.Numerics.Quaternion((float)turned.X, (float)turned.Y, (float)turned.Z, (float)turned.W), i == home && hideGround));
        }
        return seen;
    }
}
