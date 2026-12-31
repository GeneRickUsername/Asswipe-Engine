using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Physics;
using Asswipe.Systems.Physics;
using Silk.NET.Input;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Throws the player at the ground at different speeds, limp, flailing and mid air roll, and watches it come back up.</summary>
[Scenario("ragdoll-bounce", Small = true)]
public static class RagdollBounceScenarios
{
    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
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
        var foes = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatMovementComponent>(), (Entity e) => { if (e != player) foes.Add(e); });
        foreach (var foe in foes) foe.Remove<AiComponent>();
        // The engine holds physics off for its first 10 s: no ragdoll bodies before then.
        foreach (var _ in Wait(10f)) yield return null;

        var ragdolls = ScenarioApp.Sys<RagdollSystem>();
        var falls = ScenarioApp.Sys<FallSystem>();
        var spot = player.Get<TransformComponent>().Position.ToFloat();
        var bepu = ScenarioApp.Sys<BepuPhysicsSystem>();
        bool Animated() => player.Get<RagdollComponent>().Mode == RagdollMode.Animated;

        float down = 0f, back = 0f, lowest = 0f, rise = 0f, end = 0f;
        // Watches the centre of mass for a while: its fastest down, then from the hit on its fastest up, lowest, and how far it rose.
        IEnumerable Watch(float seconds, float falling)
        {
            // Falling at the speed it was thrown at; the ground has stopped it once most of that is gone.
            bool hit = false;
            down = falling; back = rise = 0f; lowest = float.MaxValue;
            for (float t = 0; t < seconds; t += ScenarioApp.LastDelta)
            {
                yield return null;
                if (Animated()) { if (rise > 0f) break; continue; }
                if (!ragdolls.Instances.TryGetValue(player, out var body) || body.DynamicBodyCount == 0) continue;
                float mass = 0f, v = 0f, y = 0f;
                foreach (var part in body.Slots)
                {
                    if (!part.Exists) continue;
                    mass += part.Mass;
                    v += bepu.GetVelocity(part.Body.Handle).Linear.Y * part.Mass;
                    y += ((float)bepu.GetPose(part.Body.Handle).Position.Y - spot.Y) * part.Mass;
                }
                v /= mass; y /= mass;
                end = y;
                if (!hit && v < -down * 0.5f) { down = MathF.Max(down, -v); lowest = y; continue; }
                hit = true;
                back = MathF.Max(back, v);
                lowest = MathF.Min(lowest, y);
                rise = MathF.Max(rise, y - lowest);
            }
        }
        void Throw(float height, Vector3 velocity)
        {
            BalanceScenarios.Heal(player);
            BalanceScenarios.Place(player, spot + new Vector3(0, height, 0), 0f);
            ref var move = ref player.Get<CombatMovementComponent>();
            move.Velocity = velocity; move.Grounded = false; move.Mode = MovementMode.Airborne;
        }
        IEnumerable Back()
        {
            if (!Animated()) ragdolls.ExitRagdoll(player, 0f);
            ref var reaction = ref player.Get<HitReactionComponent>();
            reaction.KnockedDown = reaction.HeldDown = reaction.SelfRagdoll = false;
            Throw(0f, Vector3.Zero);
            foreach (var _ in Wait(0.5f)) yield return null;
        }
        string How() => $"down {down:0.0} m/s, back up {back:0.0} m/s, lowest {lowest:0.00}, rose {rise:0.00} m, ends at {end:0.00}, {player.Get<RagdollComponent>().Mode}";

        // Fast last: it can kill.
        foreach (var (name, height, speed, limp) in new[] { ("soft", 0.3f, 0f, true), ("limp", 3f, 12f, true), ("flail", 3f, 14f, false), ("air-roll", 4f, 12f, false), ("fast", 12f, 45f, false) })
        {
            Throw(height, new Vector3(3f, -speed, 0));
            bool rolled = name != "air-roll";
            if (!rolled)
            {
                yield return null;
                Input.InjectKey(Key.ControlLeft, true);
                yield return null; yield return null;
                Input.InjectKey(Key.ControlLeft, false);
                rolled = player.Get<CombatMovementComponent>().Maneuver == Maneuver.AirFlip;
            }
            else if (limp)
            {
                Input.InjectKey(Key.Q, true);
                yield return null; yield return null;
                Input.InjectKey(Key.Q, false);
            }
            else falls.StartFlail(player, new Vector3(3f, -speed, 0));
            foreach (var _ in Watch(1.6f, speed)) yield return null;
            // An air roll's ragdoll only starts at the ground, already on its way up: how much of that is seen depends on the frame rate.
            bool late = name == "air-roll";
            if (late) down = falls.LastCrashImpactSpeed;
            bool ok = rolled && lowest > -0.1f && end > -0.1f && (speed == 0f ? back < 0.8f && rise < 0.15f : back > SurfaceRebound.Speed(down) * (late ? 0.5f : 0.7f) && back < 8f && rise > (late ? 0.1f : 0.2f));
            Report.Check(name, ok, (rolled ? "" : "never rolled; ") + How());
            foreach (var _ in Back()) yield return null;
        }
        sp.Leave();
    }
}
