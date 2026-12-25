using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Leaps, tumbles, holds on and falls in a cargo hold without gravity.</summary>
[Scenario("float")]
public static class FloatScenarios
{
    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = ScenarioApp.Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Hold");
        foreach (var _ in Wait(1f)) yield return null;
        var player = sp.PlayerEntity;
        Report.Check("load", playing && player.IsAlive() && player.Has<CombatMovementComponent>() && player.Has<AimComponent>(), sp.LastError ?? "");
        if (!player.IsAlive()) yield break;

        float height = ScenarioApp.Sys<GravitySystem>().Rules.CenterHeight;
        Vector3 Up() => Vector3.Transform(Vector3.UnitY, player.Get<TransformComponent>().Rotation);
        Vector3 Middle() => player.Get<TransformComponent>().Position.ToFloat() + Up() * height;
        CombatMovementComponent Move() => player.Get<CombatMovementComponent>();
        Vector3 Spin() => player.Has<FloatingComponent>() ? player.Get<FloatingComponent>().Spin : new Vector3(float.NaN);
        bool Inside() => Middle() is var m && MathF.Abs(m.X) < 7.9f && MathF.Abs(m.Z) < 7.9f && m.Y is > 0.1f and < 7.9f;
        // The frames of a slow test vary too much to compare times.
        bool Straight(Vector3 start, Vector3 way) => Middle() - start is var went && Vector3.Dot(went, Vector3.Normalize(way)) is > 0.5f and var along && Vector3.Distance(went, Vector3.Normalize(way) * along) < 0.05f;
        string How() => $"middle {Middle()}, up {Up()}, {Move().Velocity} m/s, spin {Spin()}, {Move().Mode}";

        Vector3 from = Middle();
        foreach (var _ in Wait(1f)) yield return null;
        Report.Check("still", Move().Mode == MovementMode.Float && Vector3.Distance(from, Middle()) < 0.1f, How());

        // Off the floor toward the ceiling.
        player.Get<AimComponent>().Pitch = 1.2f;
        Input.InjectKey(Key.Space, true);
        for (int i = 0; i < 3; i++) yield return null;
        Input.InjectKey(Key.Space, false);
        from = Middle();
        Vector3 speed = Move().Velocity;
        float t0 = 0f;
        for (; t0 < 0.7f; t0 += ScenarioApp.LastDelta) yield return null;
        Report.Check("leap", speed.Length() is > 3.5f and < 4.5f && speed.Y > 3f && Straight(from, speed) && Vector3.Distance(Move().Velocity, speed) < 0.01f, $"left at {speed}; {How()}");
        bool inside = true;
        float before = speed.Length();
        for (float t = 0; t < 4f; t += ScenarioApp.LastDelta) { yield return null; inside &= Inside(); }
        Report.Check("bump", inside && Move().Velocity.Length() < before && Move().Mode == MovementMode.Float, How());

        // A hit on the chest, in the middle of the room.
        player.Get<TransformComponent>().Position = (new Vector3(0, 4, 0) - Up() * height).ToDouble();
        player.Get<CombatMovementComponent>().Velocity = Vector3.Zero;
        player.Get<FloatingComponent>().Spin = Vector3.Zero;
        Vector3 hit = Vector3.Normalize(Vector3.Cross(Up(), MathF.Abs(Up().X) < 0.8f ? Vector3.UnitX : Vector3.UnitZ)) * 0.8f;
        player.Get<CombatMovementComponent>().PendingHitVelocity = hit;
        yield return null;
        from = Middle();
        Vector3 upright = Up(), least = upright;
        t0 = 0f;
        for (; t0 < 1.5f; t0 += ScenarioApp.LastDelta) { yield return null; if (Vector3.Dot(Up(), upright) < Vector3.Dot(least, upright)) least = Up(); }
        Report.Check("tumble", Spin().Length() > 1f && Vector3.Dot(least, upright) < 0f && Straight(from, hit), $"hit with {hit}; {How()}");

        // Next to a wall, hands stop them.
        player.Get<TransformComponent>().Position = (new Vector3(-7.2f, 4, 0) - Up() * height).ToDouble();
        Input.InjectKey(Key.F, true);
        foreach (var _ in Wait(1.2f)) yield return null;
        bool held = Move().Velocity.Length() < 0.05f && Spin().Length() < 0.05f;
        string holding = How();
        Input.InjectKey(Key.F, false);
        Report.Check("hold", held && Inside(), holding);

        // Out cold, and awake again.
        bool fell = ScenarioApp.Sys<HitReactionSystem>().KnockDown(player, 0.05f);
        foreach (var _ in Wait(1f)) yield return null;
        bool lay = player.Get<RagdollComponent>().Mode != RagdollMode.Animated;
        for (float t = 0; t < 20f && (player.Get<RagdollComponent>().Mode != RagdollMode.Animated || player.Get<HitReactionComponent>().KnockedDown); t += ScenarioApp.LastDelta) yield return null;
        foreach (var _ in Wait(1f)) yield return null;
        Report.Check("wake", fell && lay && player.Get<RagdollComponent>().Mode == RagdollMode.Animated && Inside() && Move().Mode == MovementMode.Float, $"fell {fell}, lay {lay}; {How()}");

        // In magnetic boots over the edge of the crate, and down its side.
        var armor = ScenarioApp.Sys<ArmorPieceSystem>();
        foreach (string id in new[] { "MagneticBootLeft", "MagneticBootRight" }) armor.Equip(player, id);
        ScenarioApp.Sys<SpaceSystem>().Cross(player, new Vector3D<double>(4.5, 2.0, -4.4), QuaternionExtensions.CreateFromTwoVectors(Up(), Vector3.UnitY));
        player.Get<CombatMovementComponent>().Velocity = Vector3.Zero;
        foreach (var _ in Wait(1.5f)) yield return null;
        bool stood = Move().Grounded && Move().Mode == MovementMode.Free && Up().Y > 0.99f && MathF.Abs(Move().Weight - 1.5f) < 0.01f;
        string standing = How();
        bool left = false;
        for (float t = 0; t < 2.2f && Up().Z < 0.99f; t += ScenarioApp.LastDelta)
        {
            player.Get<CombatMovementComponent>().Velocity = Vector3.Normalize(Vector3.Cross(Vector3.UnitX, Up())) * 1.5f;
            yield return null;
            left |= !Move().Grounded;
        }
        foreach (var _ in Wait(0.5f)) yield return null;
        Vector3 feet = player.Get<TransformComponent>().Position.ToFloat();
        Report.Check("boots", stood && Up().Z > 0.99f && Move().Grounded && MathF.Abs(feet.Z + 3f) < 0.05f && feet.Y < 2f, $"stood: {standing}; then feet {feet}, {(left ? "off the hull for a moment" : "always on the hull")}; {How()}");
        Input.InjectKey(Key.Space, true);
        for (int i = 0; i < 3; i++) yield return null;
        Input.InjectKey(Key.Space, false);
        foreach (var _ in Wait(0.5f)) yield return null;
        Report.Check("boots.off", Move().Mode == MovementMode.Float && Move().Velocity.Z > 2f, How());
        armor.StripAll(player);
        foreach (var _ in Wait(0.5f)) yield return null;

        // The console pulls the whole hold.
        Entity lever = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<MachineControlComponent>(), (Entity e, ref MachineControlComponent c) => { if (c.Id == "pull") lever = e; });
        player.Get<TransformComponent>().Position = (new Vector3(-2f, 2.2f, -3f) - Up() * height).ToDouble();
        player.Get<CombatMovementComponent>().Velocity = Vector3.Zero;
        for (float t = 0; t < 4f; t += ScenarioApp.LastDelta) { if (lever != Entity.Null) lever.Get<MachineControlComponent>().Value = 50f; yield return null; }
        for (float t = 0; t < 12f && player.Get<RagdollComponent>().Mode != RagdollMode.Animated; t += ScenarioApp.LastDelta) yield return null;
        foreach (var _ in Wait(1f)) yield return null;
        Report.Check("land", Move().Grounded && Move().Mode == MovementMode.Free && Up().Y > 0.99f && MathF.Abs(player.Get<TransformComponent>().Position.ToFloat().Y) < 0.05f, How());
        sp.Leave();
    }
}
