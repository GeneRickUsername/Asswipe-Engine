using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Components.Wormholes;
using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Reads the light bounced about in the Station map: in a closed room, with a hole in its wall, and with its lamp out.</summary>
[Scenario("light")]
public static class LightScenarios
{
    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var (sp, bounce) = (ScenarioApp.Sys<SinglePlayerSystem>(), ScenarioApp.Sys<BounceLightSystem>());
        var pass = bounce.Pass;
        pass.Rules.RaysPerFrame = 800_000; // frames are slow here anyway
        bool playing = sp.PlayOnGround("Station");
        for (int i = 0; i < 10; i++) yield return null;
        Entity station = Entity.Null, lamp = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<BlockGridComponent, TransformComponent>(), (Entity e) => station = e);
        // What is next to the player, who breathes, is never quite done.
        const int Good = 7;
        // Until all that the camera sees is about as good as it gets.
        IEnumerable Settle()
        {
            for (int i = 0; i < 6; i++) yield return null;
            for (int i = 0; i < 150 && pass.Cache.Chunks.Any(c => c.Listed && c.Passes < Good); i++) yield return null;
        }
        foreach (var _ in Settle()) yield return null;
        int seen = pass.Cache.Chunks.Count(c => c.Passes >= Good);
        Report.Check("load", playing && station != Entity.Null && seen > 20, $"{pass.Cache.Count} chunks, {seen} done, {pass.Cache.Waiting} waiting, {pass.Traced} traced. {sp.LastError}");
        if (station == Entity.Null) yield break;

        var grid = station.Get<TransformComponent>();
        Vector3 World(Vector3 cell) => Vector3.Transform(cell, grid.Rotation) + grid.Position.ToFloat();
        int space = ScenarioApp.Sys<SpaceSystem>().SlotOf(station);
        // The light at a place in the open, asked for as a pixel there would: the light on something level, and the share of the sky.
        IEnumerable Read(Vector3 place, Action<(float Light, float Sky)> got)
        {
            ProbeChunk? chunk = null;
            int probe = ProbeKey.At(space, 0, place).Nearest(place);
            for (int i = 0, good = 0; i < 150 && good < 8; i++)
            {
                chunk = pass.Want(space, place);
                if (chunk?.Passes >= Good) good++;
                yield return null;
            }
            var sh = pass.Read(chunk!, probe);
            got(((sh[0].Y * 0.886227f + sh[2].Y * 1.023328f) / MathF.PI, sh[0].W));
        }
        Vector3 west = World(new Vector3(2.5f, 2.5f, 4f)), outside = World(new Vector3(-0.9f, 2.5f, 4f));
        (float Light, float Sky) room = default, open = default, hole = default, dark = default;
        foreach (var _ in Read(west, r => room = r)) yield return null;
        foreach (var _ in Read(outside, r => open = r)) yield return null;
        Report.Check("room", room.Sky < 0.02f && room.Sky >= 0f && open.Sky > 0.5f && room.Light > 0.01f, $"inside {room}, outside {open}");

        long before = pass.Traced;
        for (int y = 1; y < 4; y++) ScenarioApp.Sys<BlockGridSystem>().Break(station, new BlockCell(0, y, 3));
        for (int i = 0; i < 3; i++) yield return null;
        foreach (var _ in Read(west, r => hole = r)) yield return null;
        Report.Check("hole", hole.Sky > room.Sky + 0.015f, $"inside {hole}, {pass.Traced - before} traced again");

        ScenarioApp.C.World.Query(new QueryDescription().WithAll<LightComponent, TransformComponent>(), (Entity e, ref TransformComponent t) =>
        {
            if (lamp == Entity.Null || Vector3.Distance(t.Position.ToFloat(), west) < Vector3.Distance(lamp.Get<TransformComponent>().Position.ToFloat(), west)) lamp = e;
        });
        lamp.Get<LightComponent>().Intensity = 0f;
        for (int i = 0; i < 3; i++) yield return null;
        foreach (var _ in Read(west, r => dark = r)) yield return null;

        // (As if a server had sent it: else it closes for want of a machine that holds it.)
        // A wormhole from the dark room to right below a lamp that is on lets its light in, and none any more once it is closed. The light
        // from before fades for a while yet, so what counts is what is left after it.
        Entity other = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<LightComponent, TransformComponent>(), (Entity e, ref LightComponent light) => { if (light.LightType != LightType.Directional && light.Intensity > 0f) other = e; });
        (float Light, float Sky) joined = default, closed = default;
        if (other != Entity.Null)
        {
            var under = other.Get<TransformComponent>().Position - new Silk.NET.Maths.Vector3D<double>(0, 1.4, 0);
            var mouth = ScenarioApp.C.World.Create(new WormholeMouthComponent(new Wormhole(new WormholeEnd((west + new Vector3(0, 0, 1.3f)).ToDouble(), Quaternion.Identity), new WormholeEnd(under, Quaternion.Identity), 0.7)), new ReplicatedTag());
            for (int i = 0; i < 3; i++) yield return null;
            foreach (var _ in Read(west, r => joined = r)) yield return null;
            ScenarioApp.C.World.Destroy(mouth);
            for (int i = 0; i < 3; i++) yield return null;
            foreach (var _ in Read(west, r => closed = r)) yield return null;
        }
        Report.Check("mouth", joined.Light > closed.Light * 1.5f && closed.Light >= 0f, $"{joined.Light} with a wormhole, {closed.Light} after it");

        // Once all is done, only what is next to the player, who moves, is traced again.
        foreach (var _ in Settle()) yield return null;
        before = pass.Traced;
        for (int i = 0; i < 5; i++) yield return null;
        long idle = pass.Traced - before;
        Report.Check("seen", idle < 5 * 40 && pass.Cache.Waiting < 40 && pass.Cache.Find(ProbeKey.At(space, 0, west)) is { Passes: > 0 } && pass.Cache.Count < pass.Cache.Most / 4,
            $"{pass.Cache.Count} of {pass.Cache.Most} chunks, {pass.Cache.Waiting} waiting, {idle} traced in 5 frames");
        foreach (var _ in Through(sp, pass, Good)) yield return null;
        // The cheaper setting still draws, and the timers tell what each part takes.
        ScenarioApp.Sys<GraphicsSettingsSystem>().Current.Quality = GraphicsQuality.Low;
        for (int i = 0; i < 8; i++) yield return null;
        var parts = ScenarioApp.Sys<GraphicsSettingsSystem>().Timers.Milliseconds;
        Report.Check("timers", parts.Count >= 9 && parts["Lights and shadows"] > 0.0 && parts.Values.All(double.IsFinite), string.Join(", ", parts.Select(p => $"{p.Key} {p.Value:0.0}")));
        Report.Check("lamp", dark.Light < room.Light * 0.4f && dark.Light >= 0f, $"{room.Light} with it, {dark.Light} without");
    }

    /// <summary>A mouth in sight, the other one in another space with lamps all round it.</summary>
    private static IEnumerable Through(SinglePlayerSystem sp, BounceLightPass pass, int good)
    {
        var (spaces, holes) = (ScenarioApp.Sys<SpaceSystem>(), ScenarioApp.Sys<WormholeSystem>());
        var wormhole = ScenarioApp.Sys<WormholePass>();
        int slot = spaces.OpenOnGround("Arena", out string error);
        for (int i = 0; i < 10; i++) yield return null;
        float detail = holes.Rules.Detail;
        holes.Rules.Detail = 0.12f; // the test has no graphics card
        const float radius = 0.5f, off = 2.5f;
        // Beside the player, who would fall into it.
        var near = RenderFrameContext.Eye + (RenderFrameContext.CameraForward * 2.2f + RenderFrameContext.CameraRight * 1.2f).ToDouble();
        var far = spaces.Map.Middle(slot) + new Silk.NET.Maths.Vector3D<double>(0, 1.5, 0);
        var made = new List<Entity>();
        foreach (var way in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
        {
            var at = far + (way * off).ToDouble();
            made.Add(ScenarioApp.C.World.Create(new TransformComponent { Position = at, Rotation = Quaternion.Identity, Scale = Vector3.One, WorldMatrix = Silk.NET.Maths.Matrix4X4.CreateTranslation(at) },
                new LightComponent { LightType = LightType.Point, Color = Vector3.One, Intensity = 60f, Range = 30f }));
        }
        made.Add(ScenarioApp.C.World.Create(new WormholeMouthComponent(new Wormhole(new WormholeEnd(near, Quaternion.Identity), new WormholeEnd(far, Quaternion.Identity), radius)), new ReplicatedTag()));
        List<ProbeChunk> Known() => pass.Cache.Chunks.Where(c => c.Key.Space == slot && c.Passes >= good).ToList();
        for (int i = 0; i < 12; i++) yield return null;
        for (int i = 0; i < 40 && Known().Count < 30; i++) yield return null;

        // Pixels in the mouth, and outside of it.
        (int In, int Out) Count(Func<int, int, bool> has, int width, int height)
        {
            float high = MathF.Tan(RenderFrameContext.CameraFovY / 2f), wide = high * RenderFrameContext.CameraAspect;
            var middle = (near - RenderFrameContext.Eye).ToFloat();
            var (inside, outside) = (0, 0);
            for (int y = 4; y < height; y += 9)
                for (int x = 4; x < width; x += 9)
                {
                    float u = (x + 0.5f) / width * 2f - 1f, v = 1f - (y + 0.5f) / height * 2f;
                    var way = Vector3.Normalize(RenderFrameContext.CameraForward + RenderFrameContext.CameraRight * u * wide + RenderFrameContext.CameraUp * v * high);
                    float past = Vector3.Cross(middle, way).Length() / radius;
                    if (past is > 0.9f and < 2f || !has(x, y)) continue;
                    if (past < 1f) inside++; else outside++;
                }
            return (inside, outside);
        }
        var known = Known();
        float brightest = known.Count == 0 ? 0f : known.Take(8).Max(c => Enumerable.Range(0, 4).Max(i => pass.Read(c, i * 16)[0].Y));
        var lit = SkyScenarios.Take();
        float reach = holes.Rules.LightRadii;
        holes.Rules.LightRadii = 0f;
        for (int i = 0; i < 3; i++) yield return null;
        var without = SkyScenarios.Take();
        holes.Rules.LightRadii = reach;
        pass.Enabled = false;
        for (int i = 0; i < 3; i++) yield return null;
        var flat = SkyScenarios.Take();
        pass.Enabled = true;
        for (int i = 0; i < 3; i++) yield return null;
        var all = Count((_, _) => true, lit.Width, lit.Height);
        var bounced = Count((x, y) => MathF.Abs(lit.Light(x, y) - flat.Light(x, y)) > 0.02f * flat.Light(x, y) + 0.002f, lit.Width, lit.Height);
        var shines = Count((x, y) => lit.Light(x, y) > without.Light(x, y) * 1.15f + 0.005f, lit.Width, lit.Height);
        Report.Check("beyond", slot > 0 && known.Count > 10 && brightest > 0.01f && bounced.In > all.In / 4, $"{known.Count} chunks done there, up to {brightest}, {bounced.In} of {all.In} places in the mouth look different with it, seen in {wormhole.FramesShown} frames. {error}");
        Report.Check("shine", shines.Out > all.Out / 50, $"{shines.Out} of {all.Out} places outside the mouth are brighter with the light through it");
        holes.Rules.Detail = detail;
        foreach (var e in made) ScenarioApp.C.World.Destroy(e);
        for (int i = 0; i < 3; i++) yield return null;
    }
}
