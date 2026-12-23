using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Silk.NET.Maths;
using Asswipe.Shared.Components.Mesh;

namespace Asswipe.Client.Systems.Wormholes;

/// <summary>Picks the mouth that is seen through this frame, the biggest one in the picture, or both mouths of the throat the camera is in, and
/// says what lights the other side.</summary>
public sealed class WormholeSightSystem : EntitySystem
{
    [Dependency] private WormholeSystem _wormholes = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private AirSystem _air = default!;
    [Dependency] private WormholePass _pass = default!;

    private static readonly QueryDescription Lights = new QueryDescription().WithAll<LightComponent, TransformComponent>();

    private static readonly QueryDescription Things = new QueryDescription().WithAll<RenderMeshComponent, TransformComponent>();

    private readonly List<(float Strength, FarLight Light)> _lights = [];

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Before the ground is made as fine as whoever looks at it is near.</summary>
    public override int Order => -16;

    public override void Update(float deltaTime)
    {
        _pass.Sight = null;
        var camera = RenderFrameContext.Eye;
        if (_wormholes.ThroatAt(camera) is { } around)
        {
            var eye = WormholeThroat.At(around, camera);
            // Light that has been all the way around meets the player from behind, so that is where they have to be looked at from.
            double aside = WormholeThroat.AroundLength(around) / 4.0;
            List<WormholeViews> both = [ViewsFrom(CaptureInside(around, camera)), ViewsFrom(CaptureInside(around.Back, camera))];
            if (Peopled(around)) both.AddRange([Throat(around, eye with { Side = eye.Side - aside }), Throat(around, eye with { Side = eye.Side + aside })]);
            _pass.Sight = new WormholeSight(around, SizeOf(1.0), true, eye, aside, Lens, both);
            return;
        }
        Wormhole? seen = null;
        double widest = 0.0;
        foreach (var hole in _wormholes.Open)
        {
            if (_spaces.SlotAt(hole.Near.Center) != _spaces.SlotAt(camera)) continue;
            var to = hole.Near.Center - camera;
            double wide = hole.Radius / Math.Max(to.Length, 1e-3);
            // Not too far out of the picture to bend anything in it, nor too small to make anything out, nor from inside.
            if (wide * _wormholes.Rules.SeenRadii < 1.0 || wide >= 1.0 || wide <= widest || !InPicture(to / to.Length, Math.Min(1.0, wide * Math.Max(1f, _wormholes.Rules.LensRadii)))) continue;
            (seen, widest) = (hole, wide);
        }
        if (seen is not { } through) return;
        List<WormholeViews> views = [ViewsFrom(CaptureOf(through, camera, _wormholes.Rules.CaptureHeight)), ViewsFrom(camera)];
        ThroatPlace from = default;
        if (through.HasThroat && Peopled(through))
        {
            // From before its near end, on the camera's side of it, so that everyone in it is ahead.
            from = WormholeThroat.At(through, WormholeThroat.Into(through, camera, out _)) with { Up = _wormholes.Rules.CameraHeight, Depth = -1.0 };
            views.Add(Throat(through, from));
        }
        _pass.Sight = new WormholeSight(through, SizeOf(widest), false, from, 0.0, Lens, views);
    }

    private WormholeLens Lens => _wormholes.Rules is var rules ? new WormholeLens(rules.Bend, rules.LensFall, rules.LensRadii, rules.FadeAfter, rules.LensBehind) : default;

    private WormholeViews Throat(in Wormhole hole, in ThroatPlace from) => ViewsFrom(WormholeThroat.PointAt(hole, from)) with { Ambient = _wormholes.Rules.ThroatAmbient };

    /// <summary>Pixels along a view, for a mouth that is <paramref name="wide"/> against its distance.</summary>
    private int SizeOf(double wide)
    {
        double pixels = wide * RenderFrameContext.ViewportHeight / Math.Tan(RenderFrameContext.CameraFovY / 2.0) * _wormholes.Rules.Detail;
        return Math.Clamp((int)(pixels / 32.0) * 32, 64, WormholePass.MostSize);
    }

    private WormholeViews ViewsFrom(in Vector3D<double> capture)
    {
        Gather(capture);
        var (up, level, down) = SkyAt(capture);
        return new WormholeViews(capture, _lights.Select(l => l.Light).ToList(), _wormholes.Rules.Ambient + (up + level) * _wormholes.Rules.SkyShare, up, level, down);
    }

    /// <summary>Whether there is anything to see in a throat but the throat.</summary>
    private bool Peopled(Wormhole hole)
    {
        bool any = false;
        Core.World.Query(in Things, (Entity e, ref TransformComponent at) => any = any || WormholeThroat.Holds(hole, at.WorldMatrix.GetTranslation()) && !e.Has<MapBrushComponent>());
        return any;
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
        double near = Math.Clamp(2.0 - ((camera - hole.Near.Center).Length + hole.Length) / hole.Radius, 0.0, 1.0);
        return near > 0.0 ? Vector3D.Lerp(over, hole.Across(camera, out _), near) : over;
    }

    /// <summary>The same for a camera in the throat and the far mouth.</summary>
    private Vector3D<double> CaptureInside(in Wormhole hole, in Vector3D<double> camera)
    {
        var over = hole.Far.Center + (Vector3.Transform(Vector3.UnitY, hole.Far.Facing) * _wormholes.Rules.CaptureHeight * (float)hole.Radius).ToDouble();
        var place = WormholeThroat.At(hole, camera);
        double near = Math.Clamp(1.0 - (hole.Length - place.Depth) / hole.Radius, 0.0, 1.0);
        if (near <= 0.0) return over;
        return Vector3D.Lerp(over, WormholeThroat.Out(hole.Back, WormholeThroat.PointAt(hole, place with { Depth = hole.Length }), out _), near);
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
