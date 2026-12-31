using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Systems.Physics;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Goes limp with the ragdoll key and gets up again: on the floor, crouched, on the move, after a fall, in the air and without gravity.</summary>
[Scenario("ragdoll-key", Small = true)]
public static class RagdollKeyScenarios
{
    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    static IEnumerable Press(Key key)
    {
        Input.InjectKey(key, true);
        yield return null; yield return null;
        Input.InjectKey(key, false);
        yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = ScenarioApp.Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        foreach (var _ in Wait(1f)) yield return null;
        var player = sp.PlayerEntity;
        Report.Check("load", playing && player.IsAlive() && player.Has<RagdollComponent>(), sp.LastError ?? "");
        if (!player.IsAlive()) yield break;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatMovementComponent>(), (Entity e) => { if (e != player) foes.Add(e); });
        foreach (var foe in foes) foe.Remove<AiComponent>();
        // The engine holds physics off for its first 10 s: no ragdoll bodies before then.
        foreach (var _ in Wait(10f)) yield return null;

        var ragdolls = ScenarioApp.Sys<RagdollSystem>();
        CombatMovementComponent Move() => player.Get<CombatMovementComponent>();
        Vector3 Root() => player.Get<TransformComponent>().Position.ToFloat();
        Vector3 Hips() => BalanceScenarios.Bone(player, "hips");
        bool Limp() => player.Get<RagdollComponent>().Mode == RagdollMode.Active && player.Get<HitReactionComponent>().SelfRagdoll;
        bool Animated() => player.Get<RagdollComponent>().Mode == RagdollMode.Animated;
        string How() => $"root {Root():0.00}, hips {Hips():0.00}, crouch {Move().Crouch:0.00}, {Move().Velocity:0.0} m/s, {Move().Mode}, {Move().GetUpKind}, {player.Get<RagdollComponent>().Mode}";
        var spot = Root();
        float standing = Hips().Y - spot.Y;
        // (With a foe near, standing is the combat stance, a little lower than this.)
        IEnumerable Back()
        {
            foreach (var key in new[] { Key.C, Key.W }) Input.InjectKey(key, false);
            for (float t = 0; t < 6f && (!Animated() || Move().GettingUp); t += ScenarioApp.LastDelta) yield return null;
            BalanceScenarios.Place(player, spot, 0f);
            foreach (var _ in Wait(0.8f)) yield return null;
        }

        // ------------------------------------------------------------------ limp on the spot, and up again
        foreach (var _ in Press(Key.Q)) yield return null;
        foreach (var _ in Wait(2f)) yield return null;
        Report.Check("limp", Limp() && Hips().Y - spot.Y < 0.45f && player.Get<RagdollComponent>().Muscle == 0f, How());
        bool crouches = false;
        Input.InjectKey(Key.Q, true);
        for (int i = 0; i < 2; i++) { yield return null; crouches |= Animated() && Move().Crouch > 0.95f; }
        Input.InjectKey(Key.Q, false);
        // Up through the crouch the crouch key uses: no get-up key to lie in, and it only ever rises.
        bool lay = false;
        float highest = 0f, sank = 0f, took = 0f;
        for (; took < 4f && !(Animated() && Move().Crouch < 0.3f && Hips().Y - Root().Y > standing * 0.75f); took += ScenarioApp.LastDelta)
        {
            yield return null;
            lay |= Move().GetUpKind != GetUpKind.None;
            highest = MathF.Max(highest, Hips().Y);
            sank = MathF.Max(sank, highest - Hips().Y);
        }
        Report.Check("up", !lay && crouches && took is > 0.2f and < 1.5f && sank < 0.05f, $"{took:0.00} s, through the crouch {crouches}, lay in a get-up key {lay}, sank {sank:0.00} m; {How()}");
        foreach (var _ in Back()) yield return null;

        // ------------------------------------------------------------------ crouch held: comes up into the crouch and stays there
        foreach (var _ in Press(Key.Q)) yield return null;
        foreach (var _ in Wait(1.5f)) yield return null;
        Input.InjectKey(Key.C, true);
        foreach (var _ in Press(Key.Q)) yield return null;
        foreach (var _ in Wait(0.6f)) yield return null;
        float least = 1f;
        for (float t = 0; t < 1.5f; t += ScenarioApp.LastDelta) { yield return null; least = MathF.Min(least, Move().Crouch); }
        string crouched = How();
        Input.InjectKey(Key.C, false);
        foreach (var _ in Wait(1f)) yield return null;
        Report.Check("crouch", Animated() && least > 0.9f && Move().Crouch < 0.3f, $"least crouch {least:0.00}; {crouched}; let go: {How()}");
        foreach (var _ in Back()) yield return null;

        // ------------------------------------------------------------------ a movement key held: off at once
        foreach (var _ in Press(Key.Q)) yield return null;
        foreach (var _ in Wait(1.5f)) yield return null;
        Input.InjectKey(Key.W, true);
        foreach (var _ in Press(Key.Q)) yield return null;
        var from = Root();
        foreach (var _ in Wait(1f)) yield return null;
        float went = Vector2.Distance(new(from.X, from.Z), new(Root().X, Root().Z));
        Report.Check("moves", went > 0.5f, $"{went:0.00} m in 1 s; {How()}");
        foreach (var _ in Back()) yield return null;

        // ------------------------------------------------------------------ limp off a height: the character is where its body is
        BalanceScenarios.Place(player, spot + new Vector3(0, 4f, 0), 0f);
        player.Get<CombatMovementComponent>().Grounded = false;
        player.Get<CombatMovementComponent>().Mode = MovementMode.Airborne;
        foreach (var _ in Press(Key.Q)) yield return null;
        foreach (var _ in Wait(3f)) yield return null;
        var lies = Hips();
        bool follows = Limp() && MathF.Abs(Root().Y - spot.Y) < 0.3f && Vector2.Distance(new(lies.X, lies.Z), new(Root().X, Root().Z)) < 0.2f;
        string lying = How();
        foreach (var _ in Press(Key.Q)) yield return null;
        Report.Check("fell", follows && MathF.Abs(Root().Y - spot.Y) < 0.3f, $"lying: {lying}; up: {How()}");
        foreach (var _ in Back()) yield return null;

        // ------------------------------------------------------------------ up again in the air: flies on (along the track, clear of the walls)
        BalanceScenarios.Place(player, spot + new Vector3(0, 9f, 0), 0f);
        ref var launch = ref player.Get<CombatMovementComponent>();
        launch.Velocity = new Vector3(4f, 3f, 0); launch.Grounded = false; launch.Mode = MovementMode.Airborne;
        foreach (var _ in Press(Key.Q)) yield return null;
        foreach (var _ in Wait(0.25f)) yield return null;
        ragdolls.TryGetBodyVelocity(player, "hips", out var flight);
        float height = Hips().Y;
        Input.InjectKey(Key.Q, true);
        for (int i = 0; i < 3; i++) yield return null;
        Input.InjectKey(Key.Q, false);
        Report.Check("air", Animated() && flight.X > 2f && Move().Velocity.X > flight.X * 0.7f && !Move().Grounded && MathF.Abs(Hips().Y - height) < 0.6f, $"limp {flight:0.0} m/s at {height:0.00}; {How()}");
        sp.Leave();
        foreach (var _ in Wait(0.5f)) yield return null;

        // ------------------------------------------------------------------ nothing pulls: drifts on, limp and up again
        sp.Play("Hold");
        foreach (var _ in Wait(1.5f)) yield return null;
        player = sp.PlayerEntity;
        float middle = ScenarioApp.Sys<GravitySystem>().Rules.CenterHeight;
        player.Get<TransformComponent>().Position = new Vector3D<double>(-3, 4 - middle, 0);
        player.Get<CombatMovementComponent>().Velocity = new Vector3(0.8f, 0.5f, 0);
        yield return null;
        foreach (var _ in Press(Key.Q)) yield return null;
        foreach (var _ in Wait(1.5f)) yield return null;
        ragdolls.TryGetBodyVelocity(player, "hips", out var drift);
        var at = Hips();
        string floats = How();
        foreach (var _ in Press(Key.Q)) yield return null;
        Report.Check("space", Animated() && Move().Mode == MovementMode.Float && drift.Length() > 0.5f && Vector3.Distance(Move().Velocity, drift) < 0.4f && Vector3.Distance(Hips(), at) < 0.5f,
            $"limp at {drift:0.0} m/s, {floats}; up: {How()}");
        sp.Leave();
    }

    static readonly List<Entity> foes = new();
}
