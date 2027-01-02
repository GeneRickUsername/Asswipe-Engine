using Asswipe.Shared.Physics;
using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Walks aboard the shuttle of the Dock map, flies it by its levers, runs it into a tower and steps off.</summary>
[Scenario("ship", Renders = true)]
public static class ShipScenarios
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
        var ships = Sys<ShipSystem>();
        bool playing = sp.PlayOnGround("Dock");
        foreach (var _ in Wait(1f)) yield return null;
        var player = sp.PlayerEntity;
        int ship = ships.Slots.FirstOrDefault(-1);
        Report.Check("load", playing && player.IsAlive() && ship > 0, $"{sp.LastError} ship is space {ship}");
        if (!player.IsAlive() || ship <= 0) yield break;
        Vector3D<double> At() => player.Get<TransformComponent>().Position;
        Vector3D<double> Aboard() => At() - spaces.Map.Middle(ship);
        ShipMotion Motion() => ships.MotionOf(ship)!.Value;

        // It is drawn where a ray says its hull is.
        foreach (var _ in Wait(0.5f)) yield return null;
        var picture = SkyScenarios.Take();
        float high = MathF.Tan(RenderFrameContext.CameraFovY / 2f), wide = high * RenderFrameContext.CameraAspect;
        int hull = 0, red = 0, stray = 0;
        for (int y = 4; y < picture.Height; y += 9)
            for (int x = 4; x < picture.Width; x += 9)
            {
                float u = (x + 0.5f) / picture.Width * 2f - 1f, v = 1f - (y + 0.5f) / picture.Height * 2f;
                var way = Vector3.Normalize(RenderFrameContext.CameraForward + RenderFrameContext.CameraRight * u * wide + RenderFrameContext.CameraUp * v * high);
                bool hits = ScenarioApp.C.WorldQuery.RaycastWorld(RenderFrameContext.CameraPosition, way, 100f, out var hit) && hit.Surface.IsAlive()
                    && spaces.SlotOf(hit.Surface) == ship && hit.Surface.Get<Asswipe.Shared.Components.Maps.MapBrushComponent>().Color.X > 0.6f;
                var c = picture.At(x, y);
                bool isRed = c.X > 3f * c.Y && c.X > 3f * c.Z;
                if (hits) { hull++; if (isRed) red++; } else if (isRed) stray++;
            }
        Report.Check("drawn", hull > 50 && red > hull * 0.8f && stray < hull * 0.2f, $"{red} of {hull} rays that hit the hull are red in the picture, and {stray} others");

        // Aboard on foot, up the step and in at the back.
        for (float t = 0; t < 12f && Aboard().Z is var z && (spaces.SlotOf(player) != ship || z > 1.0); t += ScenarioApp.LastDelta)
        {
            player.Get<CombatMovementComponent>().Velocity = -Vector3.UnitZ * 4f;
            yield return null;
        }
        foreach (var _ in Wait(0.7f)) yield return null;
        Report.Check("aboard", spaces.SlotOf(player) == ship && player.Get<CombatMovementComponent>().Grounded && Math.Abs(Aboard().Y) < 0.03, $"in space {spaces.SlotOf(player)} at {Aboard()}");
        if (spaces.SlotOf(player) != ship) yield break;

        // It lies on the pad, which pulls at it too.
        Report.Check("lies", Motion().Velocity.Length < 0.01 && Motion().Held.Y > 9f, $"{Motion()}");
        // Out in space nothing pulls at it.
        var pad = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<GravityBoxComponent>(), (Entity e) => { if (spaces.SlotOf(e) == 0) pad = e; });
        pad.Get<GravityBoxComponent>().Strength = 0f;
        yield return null;

        // Up by the lever, and then the lever back to its middle.
        var levers = new Dictionary<string, Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<MachineControlComponent>(), (Entity e, ref MachineControlComponent c) => levers[c.Id] = e);
        var stood = Aboard();
        IEnumerable Pull(string lever, float degrees, float seconds)
        {
            for (float t = 0; t < seconds; t += ScenarioApp.LastDelta)
            {
                levers[lever].Get<MachineControlComponent>().Value = degrees;
                yield return null;
            }
            levers[lever].Get<MachineControlComponent>().Value = 0f;
            for (int i = 0; i < 3; i++) yield return null;
        }
        double low = Motion().Position.Y;
        foreach (var _ in Pull("up", 28f, 2f)) yield return null;
        double rises = Motion().Velocity.Y;
        foreach (var _ in Wait(1f)) yield return null;
        var now = Motion();
        Report.Check("up", rises > 2 && Math.Abs(now.Velocity.Y - rises) < 0.2 && now.Position.Y > low + 3 && now.Push == Vector3.Zero, $"rose {now.Position.Y - low:0.0} m, at {rises:0.0} m/s when the lever went back and {now.Velocity.Y:0.0} a second later");
        Report.Check("crew", (Aboard() - stood).Length < 0.05 && player.Get<CombatMovementComponent>().Grounded, $"the player moved {(Aboard() - stood).Length:0.000} m aboard");

        // Turning, which steadies itself.
        foreach (var _ in Pull("turn", 28f, 1f)) yield return null;
        float turning = Motion().Turning.Length();
        foreach (var _ in Wait(3f)) yield return null;
        var facing = Vector3D.Transform(-Vector3D<double>.UnitZ, Motion().Rotation);
        Report.Check("turn", turning > 0.1f && Motion().Turning == Vector3.Zero && MathF.Abs((float)facing.X) > 0.2f, $"at {turning * 180 / MathF.PI:0} degrees a second, then still, its front toward {facing}");

        // Into the tower: it stops, and the player stays.
        ships.Set(ship, new ShipMotion(new(0, 4, -20), Quaternion<double>.Identity, new(0, 0, -20), default, default));
        foreach (var _ in Wait(3f)) yield return null;
        now = Motion();
        Report.Check("stopped", now.Velocity.Length < 0.01 && now.Position.Z - 4 is > -58.1 and < -56 && (Aboard() - stood).Length < 0.05, $"at {now.Position}, {now.Velocity.Length:0.00} m/s");

        pad.Get<GravityBoxComponent>().Strength = 1f;
        // Off the back while it goes sideways: the player keeps that speed.
        ships.Set(ship, new ShipMotion(new(0, 0.42, 0), Quaternion<double>.Identity, new(4, 0, 0), default, default));
        spaces.Cross(player, spaces.Map.Middle(ship) + new Vector3D<double>(0, 0, 3), Quaternion.Identity);
        yield return null;
        float kept = 0f;
        for (float t = 0; t < 4f && spaces.SlotOf(player) == ship; t += ScenarioApp.LastDelta)
        {
            player.Get<CombatMovementComponent>().Velocity = Vector3.UnitZ * 4f;
            yield return null;
            kept = player.Get<CombatMovementComponent>().Velocity.X;
        }
        foreach (var _ in Wait(0.5f)) yield return null;
        Report.Check("off", spaces.SlotOf(player) == 0 && kept > 2f && Math.Abs(At().Y) < 0.25, $"in space {spaces.SlotOf(player)} at {At()}, {kept:0.0} m/s sideways as they stepped off");
        sp.Leave();
    }
}
