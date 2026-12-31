using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Particles;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Spills;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Turns the gravity in the Station map toward a wall, and has the player stand, walk, fall and get up on it.</summary>
[Scenario("gravity")]
public static class GravityScenarios
{
    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = ScenarioApp.Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Station");
        for (int i = 0; i < 10; i++) yield return null;
        var player = sp.PlayerEntity;
        Report.Check("load", playing && player.IsAlive() && player.Has<CombatMovementComponent>(), sp.LastError ?? "");
        if (!player.IsAlive()) yield break;

        // The nearest wall becomes the floor.
        Vector3 Feet() => player.Get<TransformComponent>().Position.ToFloat();
        Vector3 chest = Feet() + Vector3.UnitY;
        var down = -Vector3.UnitY;
        float nearest = 20f;
        foreach (var way in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
            if (ScenarioApp.C.WorldQuery.RaycastWorld(chest, way, nearest, out var hit)) (down, nearest) = (way, hit.Distance);
        var box = ScenarioApp.C.PrototypeManager.SpawnFromPrototype("GravityBox");
        ref var at = ref box.Get<TransformComponent>();
        at.Position = chest.ToDouble();
        at.Rotation = QuaternionExtensions.CreateFromTwoVectors(-Vector3.UnitY, down);
        box.Get<GravityBoxComponent>().Size = new Vector3(40f);
        foreach (var _ in Wait(3f)) yield return null;

        Vector3 Up() => Vector3.Transform(Vector3.UnitY, player.Get<TransformComponent>().Rotation);
        float Over() => ScenarioApp.C.WorldQuery.RaycastWorld(Feet() - down * 0.5f, down, 3f, out var floor) ? floor.Distance - 0.5f : float.NaN;
        bool Stands() => player.Get<CombatMovementComponent>().Grounded && Vector3.Dot(Up(), -down) > 0.99f && MathF.Abs(Over()) < 0.1f;
        string How() => $"pulled toward {down}, up {Up()}, {Over():0.00} m over the wall, {player.Get<CombatMovementComponent>().Mode}, ragdoll {player.Get<RagdollComponent>().Mode}";
        for (float t = 0; t < 8f && player.Get<RagdollComponent>().Mode != RagdollMode.Animated; t += ScenarioApp.LastDelta) yield return null;
        foreach (var _ in Wait(0.5f)) yield return null;
        Report.Check("side.stand", Stands(), How());

        // Someone else would push the keys; the body only knows it is moving.
        Vector3 from = Feet(), along = CombatMovementSystem.Forward(-down, player.Get<CombatMovementComponent>().Yaw);
        for (int i = 0; i < 3 && ScenarioApp.C.WorldQuery.RaycastWorld(from - down, along, 2.5f, out _); i++) along = Vector3.Cross(along, down);
        for (float t = 0; t < 1f; t += ScenarioApp.LastDelta)
        {
            player.Get<CombatMovementComponent>().Velocity = along * 1.5f;
            yield return null;
        }
        Vector3 went = Feet() - from;
        Report.Check("side.walk", Stands() && Vector3.Dot(went, along) > 0.7f && MathF.Abs(Vector3.Dot(went, down)) < 0.15f, $"went {went} along {along}; {How()}");

        // Something let go of, and blood.
        var gravity = ScenarioApp.Sys<GravitySystem>();
        var item = ScenarioApp.C.PrototypeManager.SpawnFromPrototype("Battery");
        item.Get<TransformComponent>().Position = (Feet() - down * 1.5f).ToDouble();
        item.Add(new FloorItemComponent { Falling = true, To = gravity.Land(item.Get<TransformComponent>().Position), Gravity = 9.81f });
        ScenarioApp.Sys<ParticleSystem>().EmitBlood((Feet() - down * 1.2f).ToDouble(), down, 20f);
        foreach (var _ in Wait(1.5f)) yield return null;
        Vector3 lies = item.Get<TransformComponent>().Position.ToFloat();
        Report.Check("side.drop", !item.Get<FloorItemComponent>().Falling && MathF.Abs(Vector3.Dot(lies - Feet(), down)) < 0.1f, $"lies at {lies}, feet at {Feet()}");
        var stains = ScenarioApp.Sys<SpillSystem>().All().SelectMany(m => m.Map.Patches).ToList();
        Report.Check("side.blood", stains.Any(s => Vector3.Dot(s.Normal, -down) > 0.9f), string.Join(" ", stains.Select(s => s.Normal)));

        bool fell = ScenarioApp.Sys<HitReactionSystem>().KnockDown(player, 0.05f);
        foreach (var _ in Wait(1f)) yield return null;
        bool lay = player.Get<RagdollComponent>().Mode != RagdollMode.Animated;
        for (float t = 0; t < 15f && (player.Get<RagdollComponent>().Mode != RagdollMode.Animated || player.Get<HitReactionComponent>().KnockedDown); t += ScenarioApp.LastDelta) yield return null;
        foreach (var _ in Wait(2f)) yield return null;
        Report.Check("side.getup", fell && lay && Stands(), $"fell {fell}, lay {lay}; {How()}");

        ScenarioApp.Sys<HitReactionSystem>().DespawnEntity(box);
        foreach (var _ in Wait(3f)) yield return null;
        for (float t = 0; t < 15f && player.Get<RagdollComponent>().Mode != RagdollMode.Animated; t += ScenarioApp.LastDelta) yield return null;
        foreach (var _ in Wait(1f)) yield return null;
        down = -Vector3.UnitY;
        Report.Check("back", Stands(), How());
        sp.Leave();
    }
}
