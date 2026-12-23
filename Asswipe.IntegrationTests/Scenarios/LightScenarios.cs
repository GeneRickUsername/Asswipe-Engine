using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Components.Wormholes;
using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Lights;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Reads the light bounced about in the Station map: in a closed room, with a hole in its wall, and with its lamp out.</summary>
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

        // A wormhole from the dark room to right below a lamp that is on lets its light in, and none any more once it is closed. The light
        // from before fades for a while yet, so what counts is what is left after it.
        Entity other = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<LightComponent, TransformComponent>(), (Entity e, ref LightComponent light) => { if (light.LightType != LightType.Directional && light.Intensity > 0f) other = e; });
        (float Light, float Sky) joined = default, closed = default;
        if (other != Entity.Null)
        {
            var under = other.Get<TransformComponent>().Position - new Silk.NET.Maths.Vector3D<double>(0, 1.4, 0);
            var mouth = ScenarioApp.C.World.Create(new WormholeMouthComponent(new Wormhole(new WormholeEnd((west + new Vector3(0, 0, 1.3f)).ToDouble(), Quaternion.Identity), new WormholeEnd(under, Quaternion.Identity), 0.7)));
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
        // The cheaper setting still draws, and the timers tell what each part takes.
        ScenarioApp.Sys<GraphicsSettingsSystem>().Current.Quality = GraphicsQuality.Low;
        for (int i = 0; i < 8; i++) yield return null;
        var parts = ScenarioApp.Sys<GraphicsSettingsSystem>().Timers.Milliseconds;
        Report.Check("timers", parts.Count >= 9 && parts["Lights and shadows"] > 0.0 && parts.Values.All(double.IsFinite), string.Join(", ", parts.Select(p => $"{p.Key} {p.Value:0.0}")));
        Report.Check("lamp", dark.Light < room.Light * 0.4f && dark.Light >= 0f, $"{room.Light} with it, {dark.Light} without");
    }
}
