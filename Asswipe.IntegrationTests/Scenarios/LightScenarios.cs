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

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Reads the light kept for the Station map: in a closed room, with a hole in its wall, and with its lamp out.</summary>
public static class LightScenarios
{
    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var (sp, bounce) = (ScenarioApp.Sys<SinglePlayerSystem>(), ScenarioApp.Sys<BounceLightSystem>());
        bounce.Kept.Rules.RaysPerFrame = 200_000; // frames are slow here anyway
        bounce.Kept.Rules.Fade = 0.05f;
        bool playing = sp.Play("Station");
        for (int i = 0; i < 10; i++) yield return null;
        Entity station = Entity.Null, lamp = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<BlockGridComponent, TransformComponent>(), (Entity e) => station = e);
        for (int i = 0; i < 100 && bounce.Kept.Current?.Settled != true; i++) yield return null;
        var block = bounce.Kept.Current;
        Report.Check("load", playing && station != Entity.Null && block?.Settled == true, $"{block?.Count} probes {block?.Spacing} m apart, {bounce.Kept.Traced} traced. {sp.LastError}");
        if (station == Entity.Null || block == null) yield break;

        var grid = station.Get<TransformComponent>();
        Vector3 World(Vector3 cell) => Vector3.Transform(cell, grid.Rotation) + grid.Position.ToFloat();
        // The probe nearest to a place: the light on something level there, and the share of the sky.
        (float Light, float Sky) At(Vector3 place)
        {
            int probe = Enumerable.Range(0, block.Count).MinBy(p => Vector3.DistanceSquared(block.At(p), place));
            var sh = bounce.Kept.Read(probe);
            return ((sh[0].Y * 0.886227f + sh[2].Y * 1.023328f) / MathF.PI, sh[0].W);
        }
        IEnumerable Settle()
        {
            for (int i = 0; i < 3; i++) yield return null;
            for (int i = 0; i < 100 && !block.Settled; i++) yield return null;
            for (int i = 0; i < 6; i++) yield return null;
        }
        foreach (var _ in Settle()) yield return null;
        Vector3 west = World(new Vector3(2.5f, 2.5f, 4f)), outside = World(new Vector3(-0.9f, 2.5f, 4f));
        var (room, open) = (At(west), At(outside));
        Report.Check("room", room.Sky < 0.02f && room.Sky >= 0f && open.Sky > 0.5f && room.Light > 0.01f, $"inside {room}, outside {open}");

        long before = bounce.Kept.Traced;
        for (int y = 1; y < 4; y++) ScenarioApp.Sys<BlockGridSystem>().Break(station, new BlockCell(0, y, 3));
        foreach (var _ in Settle()) yield return null;
        var hole = At(west);
        Report.Check("hole", hole.Sky > room.Sky + 0.03f, $"inside {hole}, {bounce.Kept.Traced - before} traced again");

        ScenarioApp.C.World.Query(new QueryDescription().WithAll<LightComponent, TransformComponent>(), (Entity e, ref TransformComponent t) =>
        {
            if (lamp == Entity.Null || Vector3.Distance(t.Position.ToFloat(), west) < Vector3.Distance(lamp.Get<TransformComponent>().Position.ToFloat(), west)) lamp = e;
        });
        lamp.Get<LightComponent>().Intensity = 0f;
        foreach (var _ in Settle()) yield return null;
        var dark = At(west);
        // The outer grids reach far past the station, where it is all sky.
        var live = ScenarioApp.Sys<BounceLightSystem>().Live;
        for (int i = 0; i < 100 && live.Grids.Waiting > 0; i++) yield return null;
        var (lit, kept) = (new int[ProbeClipmap.Levels], new int[ProbeClipmap.Levels]);
        for (int level = 0; level < ProbeClipmap.Levels; level++)
        {
            // Along a grid's edge, above the camera: far from the station for the outer ones.
            for (int x = 0; x < 8; x++)
            {
                int place = Enumerable.Range(0, ProbeClipmap.PerLevel).First(p => live.Grids.Cell(level, p) is var c
                    && c.X == live.Grids.Base(level).X + x * 4 && c.Y == live.Grids.Base(level).Y + ProbeClipmap.Y - 1 && c.Z == live.Grids.Base(level).Z);
                var sh = live.Read(level, place);
                var cell = live.Grids.Cell(level, place);
                if (sh[1].W == cell.X && sh[2].W == cell.Y && sh[3].W == cell.Z) kept[level]++;
                if (sh[0].Y > 0f) lit[level]++;
            }
        }
        Report.Check("grids", live.Grids.Waiting == 0 && kept.All(n => n == 8) && lit[^1] == 8, $"waiting {live.Grids.Waiting}, traced for their cell {string.Join('/', kept)}, lit {string.Join('/', lit)}");
        // The cheaper setting still draws, and the timers tell what each part takes.
        ScenarioApp.Sys<GraphicsSettingsSystem>().Current.Quality = GraphicsQuality.Low;
        for (int i = 0; i < 8; i++) yield return null;
        var parts = ScenarioApp.Sys<GraphicsSettingsSystem>().Timers.Milliseconds;
        Report.Check("timers", parts.Count >= 9 && parts["Lights and shadows"] > 0.0 && parts.Values.All(double.IsFinite), string.Join(", ", parts.Select(p => $"{p.Key} {p.Value:0.0}")));
        Report.Check("lamp", dark.Light < room.Light * 0.4f && dark.Light >= 0f, $"{room.Light} with it, {dark.Light} without");
    }
}
