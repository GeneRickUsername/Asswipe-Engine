using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Client.Systems.Editor;

/// <summary>The solar system round a map that is being edited: how far out to look to see it, and how fast its time goes.</summary>
public sealed class MapSkyViewSystem : EntitySystem
{
    [Dependency] private SolarSystemSystem _solar = default!;
    [Dependency] private SolarBodySystem _bodies = default!;
    [Dependency] private RailsSystem _rails = default!;

    /// <summary>How many times its size something is looked at from.</summary>
    private const float Back = 2.6f;

    private (Entity Place, double Speed)? _own;

    /// <summary>Lets the sky go that many times as fast as the map says. 0 stops it where it is.</summary>
    public void Speed(double times)
    {
        var place = _solar.PlaceOf(0);
        if (place == Entity.Null) return;
        ref var sky = ref place.Get<SkyPlaceComponent>();
        if (_own?.Place != place) _own = (place, sky.Speed);
        double now = _solar.TimeOf(sky);
        sky.Speed = _own!.Value.Speed * times;
        _solar.SetTime(ref sky, now);
    }

    /// <summary>What to look at to see all of the solar system.</summary>
    public (Vector3 Focus, float Distance)? System()
    {
        var chart = _rails.Chart(0, 32);
        if (chart.Count == 0) return null;
        var middle = chart[0].At;
        double reach = chart.Max(c => Math.Max((c.At - middle).Length, c.Path.Count == 0 ? 0.0 : c.Path.Max(p => (p - middle).Length)));
        return (middle.ToFloat(), (float)Math.Max(reach, chart[0].Body.Radius * 1000.0) * Back);
    }

    /// <summary>What to look at to see all of the planet the map is on.</summary>
    public (Vector3 Focus, float Distance)? Planet()
    {
        if (!_bodies.TryPlanet(0, out string body, out var frame)) return null;
        return (frame.Middle.ToFloat(), _bodies.PlanetOf(body).Get<PlanetComponent>().Radius * Back);
    }

    /// <summary>The system and the planet the map is in.</summary>
    public IEnumerable<string> Names()
    {
        if (_solar.PlaceOf(0) is var place && place == Entity.Null) yield break;
        yield return place.Get<SkyPlaceComponent>().System;
        if (_bodies.TryPlanet(0, out string body, out _)) yield return body;
    }
}
