using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Blocks;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Plays the Station map: its rooms, its airlock, standing on blocks and breaking them.</summary>
public static class BlockScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static Entity Find(QueryDescription query, Func<Entity, bool> fits)
    {
        Entity found = Entity.Null;
        ScenarioApp.C.World.Query(in query, (Entity e) => { if (found == Entity.Null && fits(e)) found = e; });
        return found;
    }

    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Station");
        for (int i = 0; i < 30; i++) yield return null;
        var station = Find(new QueryDescription().WithAll<BlockGridComponent, AirMapComponent>(), _ => true);
        Report.Check("load", playing && station != Entity.Null, sp.LastError ?? "");
        if (!playing || station == Entity.Null) yield break;

        var blocks = Sys<BlockGridSystem>();
        var air = Sys<RoomAirSystem>();
        var view = Sys<BlockGridViewSystem>();
        var map = station.Get<AirMapComponent>().Map;
        float standard = air.Settings.StandardPressure;
        // Two rooms and the airlock, doors and windows counted in the room they hold air for.
        Report.Check("rooms", map.Rooms.Select(r => r.Volume).Order().SequenceEqual([28, 60, 76]) && map.Openings.All(o => !o.Doorway && o.B != AirMap.Outside),
            string.Join(", ", map.Rooms.Select(r => $"{r.Volume} m3 at {r.Pressure(standard):0.0} kPa")));

        int statics = view.StaticCount;
        Report.Check("view", view.ChunkCount == station.Get<BlockGridComponent>().Grid.Chunks.Count && statics is > 0 and < 100, $"{view.ChunkCount} chunks, {statics} boxes");

        Vector3 inWest = new(0, 1.5f, 1);
        bool wall = ScenarioApp.C.WorldQuery.RaycastWorld(inWest, -Vector3.UnitX, 20f, out var hit) && MathF.Abs(hit.Distance - 2f) < 0.01f && hit.Surface == station;
        Report.Check("solid", wall && air.RoomAt(inWest)?.Volume == 60, $"wall at {hit.Distance:0.00} m");

        foreach (var _ in Wait(2f)) yield return null;
        var player = Find(new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>(), e => e.Get<CombatMovementComponent>().PlayerControlled);
        double feet = player == Entity.Null ? double.NaN : player.Get<TransformComponent>().Position.Y;
        Report.Check("stand", Math.Abs(feet) < 0.1, $"feet at {feet:0.00} m");

        bool opened = blocks.SetOpen(station, new BlockCell(16, 1, 2), true) & blocks.SetOpen(station, new BlockCell(16, 2, 2), true);
        foreach (var _ in Wait(12f)) yield return null;
        var pressures = map.Rooms.OrderBy(r => r.Volume).Select(r => r.Pressure(standard)).ToList();
        Report.Check("airlock", opened && pressures.Count == 3 && pressures[0] < 5 && pressures.Skip(1).All(p => p > 101), string.Join(", ", pressures.Select(p => $"{p:0.0} kPa")));

        // The west wall, two metres from inWest.
        var gone = new BlockCell(0, 2, 4);
        bool broke = blocks.Break(station, gone);
        yield return null;
        yield return null;
        bool through = !ScenarioApp.C.WorldQuery.RaycastWorld(inWest, -Vector3.UnitX, 20f, out _);
        Report.Check("break", broke && through && air.RoomAt(inWest) is { Holed: true }, $"broke {broke}, open {through}");
        foreach (var _ in Wait(6f)) yield return null;
        double left = air.RoomAt(inWest)?.Pressure(standard) ?? 0;
        Report.Check("drain", left < 30, $"{left:0.0} kPa after 6 s");

        sp.Leave();
        for (int i = 0; i < 3; i++) yield return null;
        Report.Check("leave", view.ChunkCount == 0 && view.StaticCount == 0, $"{view.ChunkCount} chunks, {view.StaticCount} boxes");
    }
}
