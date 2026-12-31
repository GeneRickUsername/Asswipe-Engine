using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Silk.NET.Maths;
using Asswipe.Shared.Components.Mesh;

namespace Asswipe.Client.Systems.Wormholes;

/// <summary>Picks the mouth that is seen through this frame, the biggest one in the picture, or both mouths of the throat the camera is in.
/// Aboard a ship or a car the camera is in a space of its own, so all of this is worked out in the space of the mouth or the throat.</summary>
public sealed class WormholeSightSystem : EntitySystem
{
    [Dependency] private WormholeSystem _wormholes = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private PlaceLightSystem _light = default!;
    [Dependency] private WormholePass _pass = default!;

    private static readonly QueryDescription Things = new QueryDescription().WithAll<RenderMeshComponent, TransformComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Render;
    /// <summary>Before the ground is made as fine as whoever looks at it is near.</summary>
    public override int Order => -16;

    public override void Update(float deltaTime)
    {
        _pass.Sight = null;
        var own = RenderFrameContext.Eye;
        if (_wormholes.ThroatAround(own, out var into) is { } around)
        {
            var camera = into.Of(own);
            var eye = WormholeThroat.At(around, camera);
            // Light that has been all the way around meets the player from behind, so that is where they have to be looked at from.
            double aside = WormholeThroat.AroundLength(around) / 4.0;
            List<WormholeViews> both = [ViewsFrom(CaptureInside(around, camera)), ViewsFrom(CaptureInside(around.Back, camera))];
            if (Peopled(around)) both.AddRange([Throat(around, eye with { Side = eye.Side - aside }), Throat(around, eye with { Side = eye.Side + aside })]);
            _pass.Sight = new WormholeSight(around, camera, into.TurnFloat, into != SpacePose.Same, SizeOf(1.0, inside: true), true, eye, aside, Lens, both);
            return;
        }
        Wormhole? seen = null;
        SpacePose way = SpacePose.Same;
        double widest = 0.0;
        foreach (var hole in _wormholes.Open)
        {
            if (_wormholes.PoseTo(own, hole.Near.Center) is not { } pose || _spaces.SlotAt(pose.Of(own)) != _spaces.SlotAt(hole.Near.Center)) continue;
            var to = hole.Near.Center - pose.Of(own);
            double dist = Math.Max(to.Length, 1e-3);
            double wide = hole.Radius / dist;
            // Inside the 4D curvature zone around a mouth, space curves in all 360 degrees (including directly behind the camera),
            // so skip the frustum InPicture reject when close to the mouth so looking away never cuts out the 4D effect!
            bool inCurvatureZone = dist < hole.Radius * Math.Max(4.0, _wormholes.Rules.LensRadii * 0.6);
            if (wide * _wormholes.Rules.SeenRadii < 1.0 || (wide >= 1.0 && !hole.HasThroat) || wide <= widest
                || (!inCurvatureZone && !InPicture(Vector3D.Transform(to / dist, pose.Back.Turn), Math.Min(1.0, wide * Math.Max(1f, _wormholes.Rules.LensRadii))))) continue;
            (seen, way, widest) = (hole, pose, wide);
        }
        if (seen is not { } through) return;
        var eyes = way.Of(own);
        List<WormholeViews> views = [ViewsFrom(CaptureOf(through, eyes, _wormholes.Rules.CaptureHeight)), ViewsFrom(eyes)];
        ThroatPlace from = default;
        if (through.HasThroat && Peopled(through))
        {
            // From before its near end, on the camera's side of it, so that everyone in it is ahead.
            from = WormholeThroat.At(through, WormholeThroat.Into(through, eyes, out _)) with { Up = _wormholes.Rules.CameraHeight, Depth = -1.0 };
            views.Add(Throat(through, from));
        }
        _pass.Sight = new WormholeSight(through, eyes, way.TurnFloat, way != SpacePose.Same, SizeOf(widest, inside: false), false, from, 0.0, Lens, views);
    }

    private WormholeLens Lens => _wormholes.Rules is var rules ? new WormholeLens(rules.Bend, rules.LensFall, rules.LensRadii, rules.FadeAfter, rules.LensBehind) : default;

    private WormholeViews Throat(in Wormhole hole, in ThroatPlace from) => ViewsFrom(WormholeThroat.PointAt(hole, from)) with { Ambient = _wormholes.Rules.ThroatAmbient };

    /// <summary>Pixels along a view, for a mouth that is <paramref name="wide"/> against its distance.</summary>
    private int SizeOf(double wide, bool inside = false)
    {
        double pixels = wide * RenderFrameContext.ViewportHeight / Math.Tan(RenderFrameContext.CameraFovY / 2.0) * _wormholes.Rules.Detail;
        int maxFace = inside ? Math.Min(384, WormholePass.MostSize) : Math.Min(256, WormholePass.MostSize);
        return Math.Clamp((int)(pixels / 32.0) * 32, 64, maxFace);
    }

    private WormholeViews ViewsFrom(in Vector3D<double> capture)
    {
        var light = _light.At(capture);
        return new WormholeViews(capture, light.Lights, light.Ambient, light.SkyUp, light.SkyLevel, light.SkyDown, light.SkyAxis);
    }

    /// <summary>Whether there is anything to see in a throat but the throat.</summary>
    private bool Peopled(Wormhole hole)
    {
        // A car in it holds its people in a space of its own.
        int throat = _spaces.SlotAt(hole.Throat);
        bool any = hole.HasThroat && _ships.Slots.Any(s => _ships.Around(s) == throat);
        if (any) return true;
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
}
