using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Wormholes;

/// <summary>Picks the mouth that is seen through this frame, the biggest one in the picture, and says what lights the other side.</summary>
public sealed class WormholeSightSystem : EntitySystem
{
    [Dependency] private WormholeSystem _wormholes = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private AirSystem _air = default!;
    [Dependency] private WormholePass _pass = default!;

    private static readonly QueryDescription Lights = new QueryDescription().WithAll<LightComponent, TransformComponent>();

    private readonly List<(float Strength, FarLight Light)> _lights = [];

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Before the ground is made as fine as whoever looks at it is near.</summary>
    public override int Order => -16;

    public override void Update(float deltaTime)
    {
        _pass.Sight = null;
        var camera = RenderFrameContext.CameraPosition.ToDouble();
        Wormhole? seen = null;
        double widest = 0.0;
        foreach (var hole in _wormholes.Open)
        {
            if (_spaces.SlotAt(hole.Near.Center) != _spaces.SlotAt(camera)) continue;
            var to = hole.Near.Center - camera;
            double wide = hole.Radius / Math.Max(to.Length, 1e-3);
            // Not out of the picture, nor too small to make anything out, nor from inside.
            if (wide * _wormholes.Rules.SeenRadii < 1.0 || wide >= 1.0 || wide <= widest || !InPicture(to / to.Length, wide)) continue;
            (seen, widest) = (hole, wide);
        }
        if (seen is not { } through) return;
        double pixels = widest * RenderFrameContext.ViewportHeight / Math.Tan(RenderFrameContext.CameraFovY / 2.0) * _wormholes.Rules.Detail;
        int size = Math.Clamp((int)(pixels / 32.0) * 32, 64, WormholePass.MostSize);
        var capture = CaptureOf(through, camera, _wormholes.Rules.CaptureHeight);
        // Light that passes a long way off gets bent the most. Right at the mouth there is nothing left to bend.
        float bend = _wormholes.Rules.Bend * MathF.PI / 180f * (float)(1.0 - widest);
        Gather(capture);
        var (up, level, down) = SkyAt(capture);
        _pass.Sight = new WormholeSight(through, capture, size, bend, _lights.Select(l => l.Light).ToList(), _wormholes.Rules.Ambient + (up + level) * _wormholes.Rules.SkyShare, up, level, down);
    }

    /// <summary>Whether a ball that way, <paramref name="wide"/> being its radius against its distance, reaches into the corners of the picture.</summary>
    private static bool InPicture(in Vector3D<double> way, double wide)
    {
        double high = Math.Tan(RenderFrameContext.CameraFovY / 2.0), corner = Math.Atan(high * Math.Sqrt(1.0 + RenderFrameContext.CameraAspect * RenderFrameContext.CameraAspect));
        return Math.Acos(Math.Clamp(Vector3D.Dot(way, RenderFrameContext.CameraForward.ToDouble()), -1.0, 1.0)) < corner + Math.Asin(wide);
    }

    /// <summary>From afar the views are taken from over the middle of the far mouth, which itself is level with the floor. Close by, the
    /// point slides to where the camera would come out, so that nothing jumps when it does.</summary>
    /// <param name="high">How far up from the middle, as a share of the radius.</param>
    public static Vector3D<double> CaptureOf(in Wormhole hole, in Vector3D<double> camera, float high)
    {
        var over = hole.Far.Center + (Vector3.Transform(Vector3.UnitY, hole.Far.Facing) * high * (float)hole.Radius).ToDouble();
        double near = Math.Clamp(2.0 - (camera - hole.Near.Center).Length / hole.Radius, 0.0, 1.0);
        return near > 0.0 ? Vector3D.Lerp(over, hole.Across(camera, out _), near) : over;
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
    /// the camera.</summary>
    private (Vector3 Up, Vector3 Level, Vector3 Down) SkyAt(in Vector3D<double> capture)
    {
        var planet = _air.NearestPlanet(capture, out var centre);
        int sun = _lights.FindIndex(l => l.Light.Kind == (float)LightType.Directional);
        if (planet == Entity.Null || sun < 0 || _spaces.SlotOf(planet) != _spaces.SlotAt(capture) || !planet.Has<AtmosphereComponent>()) return default;
        var up = Vector3.Normalize((capture - centre).ToFloat());
        float high = Math.Clamp(-Vector3.Dot(_lights[sun].Light.Direction, up) * 3f, 0f, 1f);
        var light = _lights[sun].Light.Color * high;
        var rules = _wormholes.Rules;
        return (rules.SkyUp * light, rules.SkyLevel * light, rules.SkyDown * light);
    }
}
