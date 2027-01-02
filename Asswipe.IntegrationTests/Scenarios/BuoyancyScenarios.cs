using System.Collections;
using System.Diagnostics;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Audio;
using Asswipe.Client.Systems.Ocean;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Space;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Drops crates into the sea of the Sky map, and has someone stand in it in a storm.</summary>
[Scenario("buoyancy", Small = true)]
public static class BuoyancyScenarios
{
    /// <summary>Plays on without drawing, advancing the network clock virtually so waves advance without wall-clock sleeps.</summary>
    static IEnumerable<int> Tick(double seconds)
    {
        var systems = ScenarioApp.C.SystemRegistry;
        var clock = ScenarioApp.C.NetworkMessageManager.Clock;
        const float step = BepuPhysicsSystem.FixedStep;
        for (int i = 0; i < seconds / step; i++)
        {
            clock.AdvanceVirtual(step);
            systems.RunMain(step);
            systems.RunPhysics(step);
            systems.RunPostPhysics(step);
            yield return i;
        }
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var (sp, ground, seas) = (ScenarioApp.Sys<SinglePlayerSystem>(), ScenarioApp.Sys<GroundSystem>(), ScenarioApp.Sys<SeaSystem>());
        IoCManager.Resolve<BounceLightPass>().Enabled = false; // as in OceanScenarios
        bool playing = sp.Play("Sky");
        for (int i = 0; i < 10; i++) yield return null;
        var planet = ground.Nearest(default, out var frame);
        var shape = ground.Of(planet.Get<PlanetComponent>());
        double level = SeaSystem.Level(planet.Get<PlanetComponent>(), shape);
        var here = Vector3D.Normalize(frame.In(default));
        var random = new Random(3);
        double Depth(Vector3D<double> way) => shape.WaterDepthAt(way);
        Vector3D<double> Find(double from, double to, int tries = 40000) => Enumerable.Range(0, tries).Select(_ => Vector3D.Normalize(here + new Vector3D<double>(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5)))
            .Where(d => Depth(d) > from && Depth(d) < to).MaxBy(d => Vector3D.Dot(d, here));
        var player = sp.PlayerEntity;
        void Put(Vector3D<double> way, double height)
        {
            var stands = Quaternion.Normalize(QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, Vector3.Normalize(frame.OutWay(way).ToFloat())));
            ScenarioApp.Sys<SpaceSystem>().Cross(player, frame.Out(way * (shape.Radius + height)), Quaternion.Concatenate(Quaternion.Conjugate(player.Get<TransformComponent>().Rotation), stands));
            player.Get<CombatMovementComponent>().Velocity = Vector3.Zero;
        }

        // Two crates let go of over the deep sea, with the camera near.
        for (var watch = Stopwatch.StartNew(); seas.CurrentsOf(planet) == null && watch.Elapsed.TotalSeconds < 30;) yield return null;
        var currents = seas.CurrentsOf(planet)!;
        var deep = Enumerable.Range(0, 300).Select(_ => Find(15, 100, 400)).MaxBy(d => currents.At(d).Length());
        Put(deep, shape.Underfoot(deep) + 0.05);
        for (int i = 0; i < 5; i++) yield return null;
        var (physics, world) = (ScenarioApp.C.PhysicsContext, ScenarioApp.C.World);
        Entity Crate(float density, float aside) => world.Create(
            new TransformComponent { Position = frame.Out(deep * (level + 1)) + (RenderFrameContext.CameraRight * aside).ToDouble(), Rotation = Quaternion.Identity, Scale = Vector3.One },
            new RigidBodyComponent { ShapeKind = RigidBodyShapeKind.Box, MotionKind = RigidBodyMotionKind.Dynamic, Dimensions = new Vector3(0.6f), Mass = density * 0.216f });
        Entity light = Crate(400f, -2f), heavy = Crate(2500f, 2f);
        Vector3D<double> At(Entity crate) => physics.Places.Out(physics.Simulation.Bodies[crate.Get<RigidBodyComponent>().Handle].Pose.Position);
        float low = float.MaxValue, high = float.MinValue;
        double lowest = double.MaxValue, highest = double.MinValue;
        Vector3D<double> began = default;
        foreach (int step in Tick(10))
        {
            if (step == 60 * 4) began = At(light);
            if (step < 60 * 4) continue;
            float over = seas.At(At(light), true)?.Over ?? float.NaN;
            double still = frame.In(At(light)).Length - level;
            (low, high, lowest, highest) = (MathF.Min(low, over), MathF.Max(high, over), Math.Min(lowest, still), Math.Max(highest, still));
        }
        Report.Check("floats", playing && low > -0.3f && high < 0.4f && highest - lowest > 0.1, $"its middle is {low:0.00} to {high:0.00} m over the water, and went up and down by {highest - lowest:0.00} m");
        Vector3 flow = frame.OutWay(currents.At(deep).ToDouble()).ToFloat(), went = (At(light) - began).ToFloat() / 6f;
        Report.Check("drifts", Vector3.Dot(went, flow) > 0.5f * flow.LengthSquared() && flow.Length() > 0.5f, $"a current of {flow.Length():0.00} m/s, it went {Vector3.Dot(went, Vector3.Normalize(flow)):0.00} m/s along with it");
        float sunk = seas.At(At(heavy), false)?.Over ?? 0f;
        Report.Check("sinks", sunk < -10f, $"{sunk:0.0} m");

        var profiler = ScenarioApp.C.SystemRegistry.Profiler;
        // Prints what the systems cost since it was last called.
        void Costs(string? of = null)
        {
            if (of != null)
            {
                profiler.ComputeAggregates();
                Report.Info($"{of}:");
                foreach (var stats in profiler.Systems.OrderByDescending(s => s.AverageMs).Take(8)) Report.Info($"{stats.Name,-34} {stats.AverageMs,7:0.000} ms  most {stats.MaxMs,7:0.00}");
            }
            profiler.Reset();
        }

        // Far from any water nobody works out waves. Remove the test crates from Bepu and ECS so they can't stay within WaveReach.
        foreach (var crate in new[] { light, heavy })
        {
            if (crate.Has<RigidBodyComponent>() && crate.Get<RigidBodyComponent>().IsCreated)
                physics.Simulation.Bodies.Remove(crate.Get<RigidBodyComponent>().Handle);
            world.Destroy(crate);
        }
        var surf = ScenarioApp.Sys<SurfSoundSystem>();
        var dry = Find(-1000, -40);
        Put(dry, shape.Underfoot(dry) + 0.05);
        for (int i = 0; i < 3; i++) yield return null;
        foreach (int _ in Tick(1)) { }
        int moves = seas.WavesOf(planet).Moves;
        Costs();
        foreach (int _ in Tick(2)) profiler.EndFrame(0);
        moves = seas.WavesOf(planet).Moves - moves;
        Report.Check("dry", surf.Shores.Count == 0 && moves == 0, $"{-Depth(dry):0} m over the sea, {surf.Shores.Count} shores in reach, waves of {moves} times");
        Costs("on dry land");

        // Someone who wades on a usual day, and then stands up to the chest in a storm.
        var shoves = ScenarioApp.Sys<WaveShoveSystem>();
        var wades = Find(0.4, 0.5);
        Put(wades, shape.Underfoot(wades) + 0.05);
        for (int i = 0; i < 3; i++) yield return null;
        foreach (int _ in Tick(5)) { }
        Report.Check("wades", shoves.Knocked == 0 && shoves.Strongest > 0f && player.Get<RagdollComponent>().Mode == RagdollMode.Animated, $"at most {shoves.Strongest:0.00} of what it takes");
        var shore = Find(1.1, 1.3);
        Put(shore, shape.Underfoot(shore) + 0.05);
        planet.Get<OceanComponent>().WindSpeed = 20f;
        double waited = 0;
        foreach (int step in Tick(30))
        {
            waited = step * BepuPhysicsSystem.FixedStep;
            if (shoves.Knocked > 0) break;
        }
        // It carries them off.
        var from = player.Get<TransformComponent>().Position;
        foreach (int _ in Tick(0.35)) { }
        Report.Check("knocks", shoves.Knocked > 0 && player.Get<RagdollComponent>().Mode == RagdollMode.Active, $"after {waited:0.0} s, {player.Get<RagdollComponent>().Mode}, at most {shoves.Strongest:0.00} of what it takes, carried {(player.Get<TransformComponent>().Position - from).Length:0.0} m in 0.35 s");

        // What one limp body in the waves costs.
        Costs();
        foreach (int _ in Tick(4)) profiler.EndFrame(0);
        Costs($"limp in the sea, {ScenarioApp.Sys<BuoyancySystem>().InWater} parts afloat");
        sp.Leave();
    }
}
