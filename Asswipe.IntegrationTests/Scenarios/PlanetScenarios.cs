using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Ground;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Wormholes;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Silk.NET.Maths;
using Asswipe.Systems.Physics;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Plays the Sky map and has the player stand, walk and fall on the ground of its small planet, and go to another part of it through a wormhole.</summary>
[Scenario("planet", Renders = true)]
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
        solar.SetTime(ref sky, 0.0);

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
        var groundColliders = ScenarioApp.Sys<GroundColliderSystem>();
        IWorldQuery server = new MapCollisionQuery(World.Create()) { Ground = () => ground };
        var random = new Random(4);
        int hits = 0;
        float worst = 0f;
        for (int i = 0; i < 600 && hits < 200; i++)
        {
            Vector3 from = Feet() + new Vector3(random.NextSingle() * 40 - 20, 25, random.NextSingle() * 40 - 20);
            Vector3 way = Vector3.Normalize(new Vector3(random.NextSingle() - 0.5f, -1.5f, random.NextSingle() - 0.5f));
            if (!bepu.RaycastWorld(from.ToDouble(), way, 60, out var solid)) continue;
            // Ignore non-ground static obstacles in Sky.yml (e.g., Parkour stamp props and streamed tree trunks).
            if (solid.Collidable.Mobility != BepuPhysics.Collidables.CollidableMobility.Static || !groundColliders.IsGround(solid.Collidable.StaticHandle)) continue;
            if (!server.RaycastWorld(from, way, 60, out var told)) continue;
            hits++;
            worst = MathF.Max(worst, MathF.Abs(solid.Distance - told.Distance));
        }
        Report.Check("agree", hits == 200 && worst < 0.01f, $"{hits} of 200 rays hit both, at most {worst * 1000:0.0} mm apart, {groundColliders.Solid} solid tiles");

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

        // The pair of wormholes: two balls 3 m wide that stand on the ground, a quarter of the way round from each other.
        var holes = ScenarioApp.Sys<WormholeSystem>();
        holes.Rules.Detail = 0.12f; // the test has no graphics card
        Vector3 Up(Vector3D<double> at) => Vector3.Normalize((at - frame.Middle).ToFloat());
        Report.Check("mouths", holes.Open.Count == 2 && holes.Open.All(h => h.Radius == 1.5 && Math.Abs(ground.Over(h.Near.Center) - h.Raise) < 0.05 && Vector3.Dot(Vector3.Transform(Vector3.UnitY, h.Near.Facing), Up(h.Near.Center)) > 0.99999f),
            string.Join(", ", holes.Open.Select(h => $"{h.Radius * 2:0.0} m wide, middle {ground.Over(h.Near.Center):0.00} m over the ground")));
        if (holes.Open.Count == 2)
        {
            var hole = holes.Open.MinBy(h => h.Near.Center.Length);
            foreach (var (into, name) in new[] { (hole, "through"), (hole.Back, "back") })
            {
                Vector3 up = Up(into.Near.Center), front = Upright.Level(Vector3.Transform(Vector3.UnitZ, into.Near.Facing), up);
                var before = into.Near.Center + (front * 3f - up * (float)into.Raise).ToDouble();
                before += (up * (float)(0.02 - ground.Over(before))).ToDouble();
                ref var body = ref player.Get<CombatMovementComponent>();
                // Facing the mouth, and standing as one does there.
                var stands = Quaternion.Normalize(QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, up));
                ScenarioApp.Sys<SpaceSystem>().Cross(player, before, Quaternion.Concatenate(Quaternion.Conjugate(player.Get<TransformComponent>().Rotation), stands));
                body.Velocity = Vector3.Zero;
                body.Yaw = CombatMovementSystem.YawOf(up, -front);
                if (player.Has<AimComponent>()) player.Get<AimComponent>().Yaw = body.Yaw;
                foreach (var _ in Wait(0.3f)) yield return null;
                if (name == "through")
                {
                    for (var watch = System.Diagnostics.Stopwatch.StartNew(); watch.Elapsed.TotalSeconds < 60; ) { yield return null; if (tree.Settled) break; }
                    var sight = ScenarioApp.Sys<WormholePass>().Sight;
                    var there = frame.In(into.Far.Center);
                    var shape = ground.Of(planet.Get<PlanetComponent>());
                    double finest = shape.Radius * Math.PI / 2 / (1 << shape.Levels);
                    // As fine as under the camera.
                    double nearest = tree.Visible.Min(v => (v.Middle - there * (v.Middle.Length / there.Length)).Length);
                    Report.Check("behind", sight is { } s && s.Hole == into && tree.Settled && nearest < finest && tree.Visible.Count < 2000, $"looks through {sight != null}, finest ground {nearest:0} m from the far mouth, {finest:0} m wide, {tree.Visible.Count} patches");
                }
                bool crossed = false, inThroat = false;
                double strays = 0;
                double off = 0;
                float lean = 1f;
                for (float t = 0; t < 8f && !crossed; t += ScenarioApp.LastDelta)
                {
                    var on = -front;
                    if (holes.ThroatAt(player.Get<TransformComponent>().Position) is not null)
                    {
                        on = Vector3.Normalize((WormholeThroat.PointAt(into, new ThroatPlace(0, 0, 1)) - WormholeThroat.PointAt(into, default)).ToFloat());
                        inThroat = true;
                        strays = Math.Max(strays, Math.Abs(WormholeThroat.At(into, player.Get<TransformComponent>().Position).Up));
                    }
                    player.Get<CombatMovementComponent>().Velocity = on * 4f;
                    yield return null;
                    crossed = (player.Get<TransformComponent>().Position - into.Far.Center).Length < 100;
                }
                for (float t = 0; t < 0.6f; t += ScenarioApp.LastDelta)
                {
                    yield return null;
                    var at = player.Get<TransformComponent>().Position;
                    off = Math.Max(off, Math.Abs(ground.Over(at)));
                    lean = MathF.Min(lean, Vector3.Dot(CombatMovementSystem.UpOf(player), Up(at)));
                }
                Report.Check(name, crossed && inThroat && strays < 0.3 && off < 0.4 && lean > 0.99f && Stands(), $"crossed {crossed}, by a throat {inThroat}, there at most {strays:0.00} m off its floor, at most {off:0.00} m off the ground, up at least {lean:0.000}; {How()}");
            }
        }

        ScenarioApp.Sys<HitReactionSystem>().ToggleRagdoll(player);
        foreach (var _ in Wait(2f)) yield return null;
        var (physics, places) = (ScenarioApp.C.PhysicsContext.Simulation.Bodies, ScenarioApp.C.PhysicsContext.Places);
        double low = double.MaxValue, high = double.MinValue;
        for (int s = 0; s < physics.Sets.Length; s++)
        {
            ref var set = ref physics.Sets[s];
            if (!set.Allocated) continue;
            for (int i = 0; i < set.Count; i++)
            {
                double off = ground.Over(places.Out(set.SolverStates[i].Motion.Pose.Position));
                if (off > 5) continue;
                (low, high) = (Math.Min(low, off), Math.Max(high, off));
            }
        }
        Report.Check("lie", low > -0.02 && low < 0.3 && high < 1.2, $"its parts lie {low:0.00} to {high:0.00} m over the ground");
        sp.Leave();
    }
}
