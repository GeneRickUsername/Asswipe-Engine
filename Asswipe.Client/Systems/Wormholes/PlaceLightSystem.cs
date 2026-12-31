using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Wormholes;

/// <summary>Knows what lights a place in any space.</summary>
public sealed class PlaceLightSystem : EntitySystem
{
    [Dependency] private WormholeSystem _wormholes = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private AirSystem _air = default!;

    private static readonly QueryDescription Lights = new QueryDescription().WithAll<LightComponent, TransformComponent>();

    private readonly List<(float Strength, FarLight Light)> _lights = [];

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    public override int Order => -17;

    public override void Update(float deltaTime) { }

    public PlaceLight At(in Vector3D<double> place)
    {
        Gather(place);
        var (up, level, down, axis) = SkyAt(place);
        var rules = _wormholes.Rules;
        return new PlaceLight(_lights.Select(l => l.Light).ToList(), rules.Ambient + (up + level) * rules.SkyShare, up, level, down, axis);
    }

    private void Gather(Vector3D<double> capture)
    {
        _lights.Clear();
        int slot = _spaces.SlotAt(capture);
        Core.World.Query(in Lights, (Entity e, ref LightComponent light, ref TransformComponent at) =>
        {
            if (_spaces.SlotOf(e) != slot || light.Intensity <= 0f) return;
            var place = (at.WorldMatrix.GetTranslation() - capture).ToFloat();
            var way = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, at.WorldMatrix.ToFloat()));
            bool sun = light.LightType == LightType.Directional;
            float strength = sun ? float.MaxValue : light.Intensity * light.Range / (1f + place.LengthSquared());
            _lights.Add((strength, new FarLight(place, (float)light.LightType, way, light.Range, light.Color * light.Intensity, MathF.Cos(light.InnerConeAngle), MathF.Cos(light.OuterConeAngle))));
        });
        _lights.Sort((a, b) => b.Strength.CompareTo(a.Strength));
        if (_lights.Count > WormholePass.MostLights) _lights.RemoveRange(WormholePass.MostLights, _lights.Count - WormholePass.MostLights);
    }

    /// <summary>A simple daylight sky where there is air over the ground, and black where there isn't: the real sky is only worked out for
    /// the camera. Also returns the planet's radial up vector at <paramref name="capture"/> so horizons align even near the equator.</summary>
    private (Vector3 Up, Vector3 Level, Vector3 Down, Vector3 Axis) SkyAt(in Vector3D<double> capture)
    {
        var planet = _air.NearestPlanet(capture, out var centre);
        int sun = _lights.FindIndex(l => l.Light.Kind == (float)LightType.Directional);
        if (planet == Entity.Null || sun < 0 || _spaces.SlotOf(planet) != _spaces.SlotAt(capture) || !planet.Has<AtmosphereComponent>())
            return (default, default, default, Vector3.UnitY);
        var radial = (capture - centre).ToFloat();
        var up = radial.LengthSquared() > 1e-6f ? Vector3.Normalize(radial) : Vector3.UnitY;
        float high = Math.Clamp(-Vector3.Dot(_lights[sun].Light.Direction, up) * 3f, 0f, 1f);
        var light = _lights[sun].Light.Color * high;
        var rules = _wormholes.Rules;
        return (rules.SkyUp * light, rules.SkyLevel * light, rules.SkyDown * light, up);
    }
}
