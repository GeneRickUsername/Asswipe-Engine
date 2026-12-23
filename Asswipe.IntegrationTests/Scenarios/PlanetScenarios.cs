using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Ground;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Space;
using Asswipe.Systems.Physics;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Plays the Sky map and has the player stand, walk and fall on the ground of its small planet.</summary>
public static class PlanetScenarios
{
    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = ScenarioApp.Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Sky");
        for (int i = 0; i < 10; i++) yield return null;
        var player = sp.PlayerEntity;
        var ground = ScenarioApp.Sys<GroundSystem>();
        var draw = ScenarioApp.Sys<GroundDrawSystem>();
        var planet = ground.Nearest(default, out var frame);
        Report.Check("load", playing && player.IsAlive() && planet != Entity.Null && draw.Trees.ContainsKey(planet), sp.LastError ?? "");
        if (!player.IsAlive() || planet == Entity.Null) yield break;
        // Noon, to see something.
        var solar = ScenarioApp.Sys<SolarSystemSystem>();
        ref var sky = ref solar.Place(default).Get<SkyPlaceComponent>();
        sky.Speed = 0;
        solar.SetTime(ref sky, 1919 * 3600.0);

        var tree = draw.Trees[planet];
        int frames = 0;
        for (var watch = System.Diagnostics.Stopwatch.StartNew(); !tree.Settled && watch.Elapsed.TotalSeconds < 90; frames++) yield return null;
        foreach (var _ in Wait(2f)) yield return null;
        var picture = SkyScenarios.Take();
        float floor = 0f, over = 0f;
        for (int x = picture.Width / 4; x < picture.Width * 3 / 4; x++) { floor += picture.Light(x, picture.Height * 9 / 10); over += picture.Light(x, picture.Height / 20); }
        Vector3 lower = picture.At(picture.Width / 5, picture.Height * 9 / 10);
        Report.Check("drawn", tree.Settled && tree.Visible.Count is > 30 and < 1500 && floor > 0f && lower.Y > lower.Z, $"{tree.Visible.Count} patches after {frames} frames, light {floor:0} below and {over:0} above, color {lower}");

        // Physics, rays and a server without physics have the same ground.
        var bepu = ScenarioApp.Sys<BepuPhysicsSystem>();
        IWorldQuery server = new MapCollisionQuery(World.Create(), ScenarioApp.C.Blocks) { Ground = () => ground };
        var random = new Random(4);
        int hits = 0;
        float worst = 0f;
        for (int i = 0; i < 200; i++)
        {
            Vector3 from = Feet() + new Vector3(random.NextSingle() * 40 - 20, 25, random.NextSingle() * 40 - 20);
            Vector3 way = Vector3.Normalize(new Vector3(random.NextSingle() - 0.5f, -1.5f, random.NextSingle() - 0.5f));
            if (!bepu.RaycastWorld(from, way, 60, out var solid) || !server.RaycastWorld(from, way, 60, out var told)) continue;
            hits++;
            worst = MathF.Max(worst, MathF.Abs(solid.Distance - told.Distance));
        }
        Report.Check("agree", hits == 200 && worst < 0.01f, $"{hits} of 200 rays hit both, at most {worst * 1000:0.0} mm apart, {ScenarioApp.Sys<GroundColliderSystem>().Solid} solid tiles");

        Vector3 Feet() => player.Get<TransformComponent>().Position.ToFloat();
        bool Stands() => player.Get<CombatMovementComponent>().Grounded && player.Get<RagdollComponent>().Mode == RagdollMode.Animated && Math.Abs(ground.Over(Feet().ToDouble())) < 0.06;
        string How() => $"feet {ground.Over(Feet().ToDouble()):0.000} m over the ground at {Feet()}, {player.Get<CombatMovementComponent>().Mode}, {player.Get<RagdollComponent>().Mode}";
        for (float t = 0; t < 8f && player.Get<RagdollComponent>().Mode != RagdollMode.Animated; t += ScenarioApp.LastDelta) yield return null;
        Report.Check("stand", Stands(), How());

        Vector3 start = Feet(), along = CombatMovementSystem.Forward(Vector3.UnitY, player.Get<CombatMovementComponent>().Yaw);
        bool held = true;
        for (float t = 0; t < 5f; t += ScenarioApp.LastDelta)
        {
            player.Get<CombatMovementComponent>().Velocity = along * 4f;
            yield return null;
            held &= Math.Abs(ground.Over(Feet().ToDouble())) < 0.35;
        }
        foreach (var _ in Wait(0.5f)) yield return null;
        Report.Check("walk", held && Stands() && Vector3.Dot(Feet() - start, along) > 10f, $"went {(Feet() - start).Length():0.0} m, always near the ground {held}; {How()}");

        ScenarioApp.Sys<HitReactionSystem>().KnockDown(player, 0.05f);
        foreach (var _ in Wait(2f)) yield return null;
        var physics = ScenarioApp.C.PhysicsContext.Simulation.Bodies;
        double low = double.MaxValue, high = double.MinValue;
        for (int i = 0; i < physics.ActiveSet.Count; i++)
        {
            double off = ground.Over(physics[physics.ActiveSet.IndexToHandle[i]].Pose.Position.ToDouble());
            if (off > 5) continue;
            (low, high) = (Math.Min(low, off), Math.Max(high, off));
        }
        Report.Check("lie", low > -0.02 && low < 0.3 && high < 1.2, $"its parts lie {low:0.00} to {high:0.00} m over the ground");
        sp.Leave();
    }
}
