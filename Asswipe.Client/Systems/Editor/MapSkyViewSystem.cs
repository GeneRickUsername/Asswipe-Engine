using System.Numerics;
using Silk.NET.Maths;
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
    private const float Back = 2.9f;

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

    /// <summary>Scrubs the frozen orbital epoch forward or backward by <paramref name="deltaHours"/> without unfreezing time.</summary>
    public bool ScrubEpochHours(double deltaHours)
    {
        var place = _solar.PlaceOf(0);
        if (place == Entity.Null) return false;
        ref var sky = ref place.Get<SkyPlaceComponent>();
        double now = _solar.TimeOf(sky);
        _solar.SetTime(ref sky, now + deltaHours * 3600.0);
        return true;
    }

    /// <summary>What to look at to see all of the solar system.</summary>
    public (Vector3D<double> Focus, float Distance)? System()
    {
        var chart = _rails.Chart(0, 32);
        if (chart.Count == 0) return null;
        var middle = chart[0].At;
        double reach = chart.Max(c => c.Body.Radius * 1000 + Math.Max((c.At - middle).Length, c.Path.Count == 0 ? 0.0 : c.Path.Max(p => (p - middle).Length)));
        return (middle, (float)Math.Max(reach, chart[0].Body.Radius * 1000.0) * Back);
    }

    /// <summary>What to look at to see all of the planet the map is on.</summary>
    public (Vector3D<double> Focus, float Distance)? Planet()
    {
        if (!_bodies.TrySky(out var system, out _, out _) ||
            !_bodies.TryChartFrame(0, system, out int home, out _)) return null;
        return Frame(system.Bodies[home].Id);
    }

    public (Vector3D<double> Focus, float Distance)? Frame(string id)
    {
        foreach (var (body, at, _) in _rails.Chart(0, 0))
            if (body.Id == id) return (at, (float)(body.Radius * 1000 * Back));
        return null;
    }

    public string? Pick(Vector3D<double> origin, Vector3 ray, Vector2 mouse)
    {
        string? marker = null, sphere = null;
        double nearest = double.PositiveInfinity, markerDepth = double.PositiveInfinity;
        float pixels = 12f;
        var direction = Vector3D.Normalize(ray.ToDouble());
        foreach (var (body, at, _) in _rails.Chart(0, 0))
        {
            var delta = at - origin;
            double along = Vector3D.Dot(delta, direction), radius = body.Radius * 1000;
            if (along <= 0 || delta.Length <= radius) continue;
            double off = (delta - direction * along).LengthSquared;
            if (off <= radius * radius)
            {
                double entry = along - Math.Sqrt(radius * radius - off);
                if (entry < nearest) (nearest, sphere) = (entry, body.Id);
            }
            if (!EditorViewport.TryProject(at, out var screen)) continue;
            float px = Vector2.Distance(screen, mouse);
            if (px < pixels || px == pixels && along < markerDepth)
                (pixels, markerDepth, marker) = (px, along, body.Id);
        }
        return markerDepth < nearest ? marker : sphere;
    }

    public string? Cycle(string? current, int step)
    {
        var chart = _rails.Chart(0, 0);
        if (chart.Count == 0) return null;
        int i = chart.FindIndex(x => x.Body.Id == current);
        return chart[i < 0 ? (step > 0 ? 0 : chart.Count - 1) : (i + step + chart.Count) % chart.Count].Body.Id;
    }

    /// <summary>The system and the planet the map is in.</summary>
    public IEnumerable<string> Names()
    {
        if (_solar.PlaceOf(0) is var place && place == Entity.Null) yield break;
        yield return place.Get<SkyPlaceComponent>().System;
        if (_bodies.TryPlanet(0, out string body, out _)) yield return body;
    }
}
