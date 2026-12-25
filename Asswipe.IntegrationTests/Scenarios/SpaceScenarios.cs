using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Atmosphere;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Plays the Station map, opens the Arena beside it as a space, and sends the player there and back.</summary>
[Scenario("spaces")]
public static class SpaceScenarios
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
        var spaces = Sys<SpaceSystem>();
        bool playing = sp.PlayOnGround("Station");
        foreach (var _ in Wait(1f)) yield return null;
        var player = sp.PlayerEntity;
        Report.Check("load", playing && player.IsAlive(), sp.LastError ?? "");
        if (!player.IsAlive()) yield break;

        int slot = spaces.OpenOnGround("Arena", out string error);
        foreach (var _ in Wait(0.5f)) yield return null;
        var middle = spaces.Map.Middle(slot);
        int there = 0, here = 0;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<MapEntityComponent, TransformComponent>(), (Entity e) =>
        {
            if (spaces.SlotOf(e) == slot != (e.Get<MapEntityComponent>().MapId == "Arena")) here += 1000;
            if (spaces.SlotOf(e) == slot) there++; else here++;
        });
        Report.Check("open", slot > 0 && there > 5 && here is > 0 and < 1000, $"space {slot} at {middle}: {there} things there, {here} here. {error}");
        if (slot <= 0) yield break;

        // Each has its own air: the station floats in nothing, the arena is outdoors.
        var air = Sys<AirSystem>();
        float outside = air.AirAt(new Vector3D<double>(0, 50, 0)).Pressure, arena = air.AirAt(middle + new Vector3D<double>(0, 2, 0)).Pressure;
        Report.Check("air", outside < 1f && arena > 90f, $"{outside:0.0} kPa outside the station, {arena:0.0} in the arena");

        Vector3D<double> At() => player.Get<TransformComponent>().Position;
        var home = At();
        float yaw = player.Get<CombatMovementComponent>().Yaw;
        spaces.Cross(player, Sys<MapSystem>().FindSpawn(SpawnKind.Player, slot).Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f));
        float turned = MathF.IEEERemainder(player.Get<CombatMovementComponent>().Yaw - yaw, MathF.Tau);
        foreach (var _ in Wait(2f)) yield return null;

        // It stands still there, although it is 8 km from the origin.
        double low = double.MaxValue, high = double.MinValue;
        foreach (var _ in Wait(1f)) { low = Math.Min(low, At().Y); high = Math.Max(high, At().Y); yield return null; }
        bool ground = ScenarioApp.C.WorldQuery.RaycastWorld(At().ToFloat() + Vector3.UnitY, -Vector3.UnitY, 3f, out var hit);
        Report.Check("cross.stands", spaces.SlotOf(player) == slot && player.Get<CombatMovementComponent>().Grounded && player.Get<RagdollComponent>().Mode == RagdollMode.Animated && ground && MathF.Abs(hit.Distance - 1f) < 0.03f && high - low < 0.004,
            $"at {At() - middle} of space {spaces.SlotOf(player)}, {hit.Distance - 1f:0.000} m over the floor, moved {(high - low) * 1000:0.0} mm up and down, {player.Get<RagdollComponent>().Mode}");
        Report.Check("cross.turns", MathF.Abs(turned - MathF.PI / 2f) < 0.01f, $"{turned * 180f / MathF.PI:0} degrees");
        float camera = (float)(RenderFrameContext.CameraPosition.ToDouble() - At()).Length;
        Report.Check("cross.camera", camera < 6f, $"{camera:0.0} m from the player");
        Report.Check("close.refused", !spaces.Close(slot), "a player is in it");

        // Someone who falls out of it comes back in it.
        player.Get<TransformComponent>().Position = middle + new Vector3D<double>(0, -420, 0);
        foreach (var _ in Wait(1f)) yield return null;
        Report.Check("fall", spaces.SlotOf(player) == slot && (At() - middle).Length < 60, $"at {At() - middle}");

        // Nothing pulls in a space where nothing makes gravity.
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<GravityBoxComponent>(), (Entity e) => { if (spaces.SlotOf(e) == slot) e.Get<GravityBoxComponent>().Strength = 0f; });
        for (int i = 0; i < 3; i++) yield return null;
        var pull = Sys<GravitySystem>();
        Report.Check("gravity", pull.At(middle).Length() < 1e-4f && pull.At(home).Y < -0.99f, $"{pull.At(middle)} there, {pull.At(home)} here");

        spaces.Cross(player, home, Quaternion.Identity);
        foreach (var _ in Wait(1f)) yield return null;
        bool closed = spaces.Close(slot);
        int left = 0;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<MapEntityComponent>(), (Entity e) => { if (e.Get<MapEntityComponent>().MapId == "Arena") left++; });
        for (int i = 0; i < 5; i++) yield return null;
        Report.Check("close", closed && left == 0 && !spaces.Map.Several && spaces.SlotOf(player) == 0 && (At() - home).Length < 1, $"{left} things left of it, player at {At()}");
        sp.Leave();
    }
}
