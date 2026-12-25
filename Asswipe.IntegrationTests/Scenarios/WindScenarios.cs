using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Breaks a hole in the station, and opens a wormhole from an arena full of air into space and into the empty room.</summary>
[Scenario("wind")]
public static class WindScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        Sys<WormholeSystem>().Rules.SeenRadii = 0f; // the test has no graphics card, and needs no view
        bool playing = sp.PlayOnGround("Station");
        foreach (var _ in Wait(0.5f)) yield return null;
        var player = sp.PlayerEntity;
        Entity station = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AirMapComponent, TransformComponent>(), (Entity e) => station = e);
        int slot = Sys<SpaceSystem>().OpenOnGround("Arena", out string error);
        foreach (var _ in Wait(0.5f)) yield return null;
        Report.Check("load", playing && player.IsAlive() && station != Entity.Null && slot > 0, $"{sp.LastError} {error}");
        if (!player.IsAlive() || station == Entity.Null || slot <= 0) yield break;

        // Nobody holds their breath as long as this takes.
        var middle = Sys<SpaceSystem>().Map.Middle(slot);
        Sys<SpaceSystem>().Cross(player, middle + new Vector3D<double>(33, 0, -4), Quaternion.Identity);
        var (wind, rooms) = (Sys<WindSystem>(), Sys<RoomAirSystem>());
        var grid = station.Get<TransformComponent>();
        Vector3 World(Vector3 cell) => Vector3.Transform(cell, grid.Rotation) + grid.Position.ToFloat();
        // The west wall.
        var gone = new BlockCell(0, 2, 4);
        Vector3 inside = World(gone.Center + Vector3.UnitX), outward = Vector3.Transform(-Vector3.UnitX, grid.Rotation);
        bool calm = wind.Field.At(inside.ToDouble(), out _) == Vector3.Zero;
        bool broke = Sys<BlockGridSystem>().Break(station, gone);
        foreach (var _ in Wait(0.4f)) yield return null;
        Vector3 blows = wind.Field.At(inside.ToDouble(), out float density);
        Report.Check("hole", calm && broke && Vector3.Dot(blows, outward) > 1f && density > 0.3f, $"{blows} m/s of {density:0.00} kg/m3 one metre inside");
        for (float t = 0; t < 40f && rooms.ZoneAt(inside.ToDouble()) != null; t += ScenarioApp.LastDelta) yield return null;
        foreach (var _ in Wait(0.5f)) yield return null;
        Report.Check("still", wind.Field.At(inside.ToDouble(), out _) == Vector3.Zero, $"{wind.Field.At(inside.ToDouble(), out _)} m/s when it was empty");

        // From an arena with air to somewhere outside the station.
        Entity Mouth(Vector3D<double> at)
        {
            var made = ScenarioApp.C.PrototypeManager.SpawnFromPrototype("WormholeMouth");
            ref var t = ref made.Get<TransformComponent>();
            t.Position = at;
            t.WorldMatrix = t.LocalMatrix;
            return made;
        }
        var there = Mouth(middle + new Vector3D<double>(28, 0, -4));
        var here = Mouth(new Vector3D<double>(60, 0, 0));
        for (float t = 0; t < 4f && Sys<WormholeSystem>().Open.Count < 2; t += ScenarioApp.LastDelta) yield return null;
        foreach (var _ in Wait(0.5f)) yield return null;
        Vector3 Pulled(Vector3 mouth, Vector3 off) => wind.Field.At((mouth + off).ToDouble(), out _);
        Vector3 mouth = (middle + new Vector3D<double>(28, 0, -4)).ToFloat(), other = new(60, 0, 0);
        float draws = -Pulled(mouth, Vector3.UnitX * 5f).X, spills = Pulled(other, Vector3.UnitX * 5f).X;
        Report.Check("mouth", draws is > 6f and < 8f && MathF.Abs(draws - spills) < 0.1f, $"5 m from it {draws:0.0} m/s toward the mouth with air, {spills:0.0} m/s away from the one in space");
        Sys<SpaceSystem>().Cross(player, middle + new Vector3D<double>(33, 0, -4), Quaternion.Identity);
        player.Get<CombatMovementComponent>().Velocity = Vector3.Zero;
        foreach (var _ in Wait(0.3f)) yield return null;
        double from = player.Get<TransformComponent>().Position.X;
        bool awake = true;
        for (float t = 0; t < 2f; t += ScenarioApp.LastDelta) { yield return null; awake &= player.Get<CombatMovementComponent>().Mode == MovementMode.Free; }
        var at = player.Get<TransformComponent>().Position - middle;
        double slid = from - player.Get<TransformComponent>().Position.X;
        Report.Check("drag", awake && slid is > 0.15 and < 3 && Math.Abs(at.Z + 4) < 0.3, $"slid {slid:0.00} m toward the mouth in 2 s, {(awake ? "on their feet" : "knocked out")}");

        // The hole mended, and the mouth in the room behind it.
        Sys<WormholeSystem>().DespawnEntity(here);
        Sys<BlockGridSystem>().Place(station, gone, "Structure", BlockSide.Down);
        foreach (var _ in Wait(0.3f)) yield return null;
        Vector3 room = World(new Vector3(3f, 1f, 3f));
        double before = rooms.RoomAt((room + Vector3.UnitY).ToDouble())?.Pressure(rooms.Settings.StandardPressure) ?? -1;
        here = Mouth(room.ToDouble());
        foreach (var part in new[] { here, there }) part.Get<WormholePartComponent>().Radius = 1f;
        foreach (var _ in Wait(8f)) yield return null;
        double after = rooms.RoomAt((room + Vector3.UnitY).ToDouble())?.Pressure(rooms.Settings.StandardPressure) ?? -1;
        Report.Check("fill", before is >= 0 and < 5 && after > 60, $"{before:0.0} kPa before, {after:0.0} after, {Sys<WormholeSystem>().Open.Count} mouths");
        sp.Leave();
    }
}
