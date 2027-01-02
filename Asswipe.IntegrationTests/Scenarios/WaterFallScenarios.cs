using System.Collections;
using System.Diagnostics;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Ocean;
using Asswipe.Shared.Systems.Space;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Lets someone fall into the sea of the Sky map at several speeds, over deep and shallow water.</summary>
[Scenario("water-falls", Small = true)]
public static class WaterFallScenarios
{
    /// <summary>What a fall did: the damage of its impacts, the hardest braking (g), how deep the hips got (m), and how it moves in the end.</summary>
    private readonly record struct Fall(float Damage, float Brakes, float Deepest, RagdollMode Mode, MovementMode Moves, float Before);

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var (sp, ground, seas) = (ScenarioApp.Sys<SinglePlayerSystem>(), ScenarioApp.Sys<GroundSystem>(), ScenarioApp.Sys<SeaSystem>());
        IoCManager.Resolve<BounceLightPass>().Enabled = false; // as in OceanScenarios
        sp.Play("Sky");
        for (int i = 0; i < 10; i++) yield return null;
        var planet = ground.Nearest(default, out var frame);
        var shape = ground.Of(planet.Get<PlanetComponent>());
        double level = SeaSystem.Level(planet.Get<PlanetComponent>(), shape);
        var here = Vector3D.Normalize(frame.In(default));
        var random = new Random(3);
        double Depth(Vector3D<double> way) => shape.WaterDepthAt(way);
        Vector3D<double> Find(double from, double to) => Enumerable.Range(0, 40000).Select(_ => Vector3D.Normalize(here + new Vector3D<double>(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5)))
            .Where(d => Depth(d) > from && Depth(d) < to).MaxBy(d => Vector3D.Dot(d, here));
        var player = sp.PlayerEntity;
        var ragdolls = ScenarioApp.Sys<RagdollSystem>();
        var systems = ScenarioApp.C.SystemRegistry;

        Fall Drop(Vector3D<double> way, float speed)
        {
            ScenarioApp.Sys<BodySystem>().Restore(player);
            ragdolls.ExitRagdoll(player, 0f);
            ref var reaction = ref player.Get<HitReactionComponent>();
            (reaction.KnockedDown, reaction.HeldDown) = (false, false);
            for (int i = 0; i < 5; i++) systems.RunMain(BepuPhysicsSystem.FixedStep);
            double waterR = shape.Radius + shape.WaterLevelAt(way);
            Vector3 up = Vector3.Normalize(frame.OutWay(way).ToFloat());
            // Some way up, for it to flail as it does in a long fall.
            var stands = Quaternion.Normalize(QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, up));
            float dropLead = speed >= 15f ? 0.25f : 0.5f;
            ScenarioApp.Sys<SpaceSystem>().Cross(player, frame.Out(way * (waterR + 1.5 + speed * dropLead)), Quaternion.Concatenate(Quaternion.Conjugate(player.Get<TransformComponent>().Rotation), stands));
            player.Get<CombatMovementComponent>().Mode = MovementMode.Airborne;
            player.Get<CombatMovementComponent>().Grounded = false;
            player.Get<CombatMovementComponent>().Velocity = -up * speed;
            if (speed >= 15f)
                ScenarioApp.Sys<Asswipe.Client.Systems.Movement.FallSystem>().StartFlail(player, -up * speed);
            ragdolls.RecentImpacts.Clear();
            float damage = 0f, brakes = 0f, deepest = 0f, last = speed, before = 0f;
            for (int i = 0; i < 60 * 4; i++)
            {
                systems.RunMain(BepuPhysicsSystem.FixedStep);
                systems.RunPhysics(BepuPhysicsSystem.FixedStep);
                systems.RunPostPhysics(BepuPhysicsSystem.FixedStep);
                bool limp = player.Get<RagdollComponent>().Mode != RagdollMode.Animated;
                float down = -Vector3.Dot(limp ? ragdolls.RootBodyVelocity(player) : player.Get<CombatMovementComponent>().Velocity, up);
                float over = (float)(frame.In(limp && ragdolls.TryGetRootBodyPose(player, out var p, out _) ? p : player.Get<TransformComponent>().Position).Length - waterR);
                if (over > 1.5f) before = down;
                if (over < 1.5f) brakes = MathF.Max(brakes, (last - down) * 60f / 9.81f);
                (last, deepest) = (down, MathF.Max(deepest, -over));
            }
            damage = ragdolls.RecentImpacts.Sum(r => r.Damage);
            return new Fall(damage, brakes, deepest, player.Get<RagdollComponent>().Mode, player.Get<CombatMovementComponent>().Mode, before);
        }

        var deep = Find(25, 200);
        string Told(in Fall f) => $"{f.Before:0.0} m/s, damage {f.Damage:0}, braked with {f.Brakes:0} g, {f.Deepest:0.0} m deep, {f.Mode} {f.Moves}";
        // It has swum on its own once the water had stopped it.
        foreach (float speed in new[] { 10f, 20f })
        {
            var fell = Drop(deep, speed);
            Report.Check($"deep-{speed:0}", fell is { Damage: 0f, Brakes: < 20f, Deepest: > 1.5f, Moves: MovementMode.Swim }, Told(fell));
            yield return null;
        }
        var fast = Drop(deep, 45f);
        Report.Check("deep-45", fast is { Damage: > 20f, Brakes: < 25f, Deepest: > 6f }, Told(fast));
        yield return null;
        var bottom = Drop(Find(0.8, 1.0), 20f);
        Report.Check("shallow", bottom.Damage > 0f, Told(bottom));
        sp.Leave();
    }
}
