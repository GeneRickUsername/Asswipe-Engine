using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Movement;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;
using Asswipe.Shared.Components.IK;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// The active-ragdoll balance in the Arena: a foe is hit and the Capture Point stepping, impact compliance and
/// fall/recovery systems have to deal with it. Every check prints a RESULT line (see <see cref="BalanceTests"/>).
/// </summary>
[Scenario("balance")]
public static class BalanceScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static Entity Player => Sys<SinglePlayerSystem>().PlayerEntity;
    static Vector3 Pos(Entity e) => e.Get<TransformComponent>().Position.ToFloat();

    internal static Vector3 Bone(Entity e, string bone)
    {
        var map = new Dictionary<string, Entity>(StringComparer.Ordinal);
        SkeletonHierarchy.BuildBoneNameMap(e, map);
        return SkeletonHierarchy.ComputeWorldMatrix(map[bone]).GetTranslation().ToFloat();
    }

    internal static void Place(Entity e, Vector3 at, float yaw)
    {
        ref var t = ref e.Get<TransformComponent>();
        t.Position = new Vector3D<double>(at.X, at.Y, at.Z);
        t.Rotation = CombatMovementSystem.Orientation(Vector3.UnitY, yaw);
        ref var m = ref e.Get<CombatMovementComponent>();
        m.Velocity = Vector3.Zero; m.Yaw = yaw; m.Maneuver = Maneuver.None;
        if (e.Has<AimComponent>()) e.Get<AimComponent>().Yaw = yaw;
        if (!e.Has<TransformDirtyComponent>()) e.Add(new TransformDirtyComponent());
    }

    internal static void Heal(Entity e)
    {
        Sys<DamageSystem>().Restore(e);
        Sys<BodySystem>().Restore(e);
        Sys<NerveSystem>().Restore(e);
        Sys<CirculationSystem>().Restore(e);
        Sys<LimbConditionSystem>().Restore(e);
        Sys<HitReactionSystem>().Revive(e);
        if (e.Has<KnockoutComponent>()) { ref var k = ref e.Get<KnockoutComponent>(); k.Daze = 0f; k.State = KnockoutState.None; k.Time = 0f; }
        if (e.Has<CombatMovementComponent>()) { ref var m = ref e.Get<CombatMovementComponent>(); m.Woozy = 0f; m.StumbleVelocity = Vector3.Zero; m.WoozyCrouch = 0f; m.LeanOffset = Vector2.Zero; }
        Sys<BalanceSystem>().Reset(e);
    }

    /// <summary>
    /// Tuning hook: BALANCE_SET="CapturePointStepSystem.SwingSpeed=4;ArmSelfPreservationSystem.LungeGain=0" sets system
    /// properties before the scenario runs (BALANCE_ONLY="tap,kick" runs only those blows).
    /// </summary>
    static void ApplyOverrides()
    {
        var spec = Environment.GetEnvironmentVariable("BALANCE_SET");
        if (string.IsNullOrWhiteSpace(spec)) return;
        foreach (var item in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = item.Split('=', 2); var dot = eq[0].Split('.', 2);
            if (eq.Length < 2 || dot.Length < 2) continue;
            var system = ScenarioApp.C.SystemRegistry.GetType().GetMethods().First(m => m.Name == "GetSystem" && m.IsGenericMethod);
            var type = AppDomain.CurrentDomain.GetAssemblies().SelectMany(a => { try { return a.GetTypes(); } catch { return Array.Empty<Type>(); } }).FirstOrDefault(t => t.Name == dot[0]);
            var instance = type == null ? null : system.MakeGenericMethod(type).Invoke(ScenarioApp.C.SystemRegistry, null);
            var property = type?.GetProperty(dot[1]);
            if (instance == null || property == null) { Report.Info($"override {item}: not found"); continue; }
            property.SetValue(instance, Convert.ChangeType(eq[1], property.PropertyType, System.Globalization.CultureInfo.InvariantCulture));
            Report.Info($"override {item}");
        }
    }

    static bool Only(string blow) => Environment.GetEnvironmentVariable("BALANCE_ONLY") is not { Length: > 0 } o || o.Split(',').Contains(blow);

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 60; i++) yield return null;

        var p = Player;
        Entity foe = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent>(), (Entity e) => { if (foe == Entity.Null) foe = e; });
        Report.Check("foe", p != Entity.Null && foe != Entity.Null);
        if (foe == Entity.Null) yield break;
        foe.Remove<AiComponent>();
        // The engine holds physics off for its first 10 s: no ragdoll bodies before then.
        for (float w = 0; w < 10.5f; w += ScenarioApp.LastDelta) yield return null;

        var foeSpot = Pos(p) + new Vector3(2.6f, 0, 0);
        var spot = Pos(p) + new Vector3(-1.2f, 0, 0.9f);
        var damage = Sys<DamageSystem>();
        var reactions = Sys<HitReactionSystem>();
        var rag = Sys<RagdollSystem>();
        var cps = Sys<CapturePointStepSystem>();
        var compliance = Sys<ImpactComplianceSystem>();
        Sys<WoundCareSystem>().Enabled = false;
        ApplyOverrides();

        void HoldPlayer() => Place(p, spot, MathF.PI / 2f);
        IEnumerator Settle(float secs)
        {
            for (float t = 0; t < secs; t += ScenarioApp.LastDelta)
            {
                HoldPlayer();
                if (foe.Get<RagdollComponent>().Mode == RagdollMode.Animated) Place(foe, foeSpot, -MathF.PI / 2f);
                foe.Get<CombatActionComponent>().Intent = default;
                yield return null;
            }
        }
        IEnumerator Reset()
        {
            // Back on its feet first (a collapsed body gets up), then healed and put back on its spot.
            for (float w = 0; w < 10f && (foe.Get<RagdollComponent>().Mode != RagdollMode.Animated || foe.Get<CombatMovementComponent>().GettingUp); w += ScenarioApp.LastDelta)
            { HoldPlayer(); yield return null; }
            Heal(foe);
            if (foe.Get<RagdollComponent>().Mode != RagdollMode.Animated) rag.ExitRagdoll(foe, 0.01f);
            var s = Settle(1.2f); while (s.MoveNext()) yield return null;
        }

        // One blow and what the balance does with it, until it has caught itself or gone down.
        float standingHips = 0f;
        (bool Stumbled, bool Caught, int Steps, float MinHips, float Travel, float Seconds) outcome = default;
        (bool SawSupport, bool SawOutside, float Braced, float Damped) support = default;
        IEnumerator Watch(float seconds)
        {
            int steps0 = cps.Steps, caught0 = Sys<StumbleSystem>().StumblesCaught, lost0 = Sys<StumbleSystem>().StumblesLost;
            Report.Info($"push: carried {Sys<StumbleSystem>().LastPush.Carried}, speed {Sys<StumbleSystem>().LastPush.Speed:0.00}, impulse {Sys<StumbleSystem>().LastPush.Impulse:0.0}");
            var start = Bone(foe, "hips");
            standingHips = start.Y;
            outcome = default;
            support = default;
            outcome.MinHips = start.Y;
            yield return null;
            outcome.Stumbled = foe.Get<HitReactionComponent>().Stumbling;
            float t = 0f;
            for (; t < seconds; t += ScenarioApp.LastDelta)
            {
                HoldPlayer();
                yield return null;
                if (foe.Has<BalanceMetricsComponent>())
                {
                    var bm = foe.Get<BalanceMetricsComponent>();
                    if (bm.InSupport) { support.SawSupport = true; support.Braced += bm.BracedSpeed; support.Damped += bm.DampedSpeed; }
                    else if (bm.SupportOutside > 0.06f && bm.SupportOutside < 100f) support.SawOutside = true;
                }
                if (Environment.GetEnvironmentVariable("BALANCE_TRACE") != null && (t < 0.4f || (int)(t * 4) != (int)((t - ScenarioApp.LastDelta) * 4)) && foe.Has<BalanceMetricsComponent>())
                {
                    var tm = foe.Get<BalanceMetricsComponent>();
                    Report.Info($"t {t:0.00} hipsY {Bone(foe, "hips").Y:0.00} tilt {tm.PelvisTiltAngle:0} {tm.Strategy} inSupport {tm.InSupport} out {tm.SupportOutside:0.00} capErr {tm.CaptureError:0.00} comV {tm.CoMVelocity.Length():0.00} horiz {new Vector2(tm.CoMVelocity.X, tm.CoMVelocity.Z).Length():0.00} muscle {foe.Get<RagdollComponent>().Consciousness:0.00} swing {tm.ActiveSwingFoot} L{(tm.Left.Contact ? 1 : 0)}R{(tm.Right.Contact ? 1 : 0)}");
                }
                var hips = Bone(foe, "hips");
                outcome.MinHips = MathF.Min(outcome.MinHips, hips.Y);
                outcome.Travel = MathF.Max(outcome.Travel, new Vector2(hips.X - start.X, hips.Z - start.Z).Length());
                if (Sys<StumbleSystem>().StumblesCaught > caught0 || Sys<StumbleSystem>().StumblesLost > lost0) break;
            }
            outcome.Caught = Sys<StumbleSystem>().StumblesCaught > caught0;
            outcome.Steps = cps.Steps - steps0;
            outcome.Seconds = t;
            Report.Info($"{(outcome.Caught ? "caught" : "down: " + Sys<StumbleSystem>().LastStumbleLoss)} after {t:0.00} s, {outcome.Steps} steps, carried {outcome.Travel:0.00} m, hips {standingHips:0.00} -> min {outcome.MinHips:0.00}");
        }

        void Chest(float share)
        {
            var hr = foe.Get<HitReactionComponent>();
            float impulse = hr.KnockdownThreshold * share * MathF.Max(0.05f, hr.Stability);
            var chest = Bone(foe, "chest");
            reactions.React(new CharacterHitEvent(foe, "chest", new Vector3D<double>(chest.X, chest.Y, chest.Z), new Vector3(1, 0, 0), impulse, 0f, HitFlags.None));
        }

        // ------------------------------------------------------------------ a light tap: posture only, no fall
        if (Only("tap"))
        {
            var r = Reset(); while (r.MoveNext()) yield return null;
            Chest(0.15f);
            var w = Watch(6f); while (w.MoveNext()) yield return null;
            // Knockback is momentum over the body's mass: a tap barely moves a 75 kg body, so it takes it on the spot.
            Report.Check("tap.no-stumble", !outcome.Stumbled, $"{outcome.Steps} steps");
            Report.Check("tap.upright", outcome.MinHips > standingHips * 0.9f, $"hips min {outcome.MinHips:0.00} of {standingHips:0.00}");
        }

        // ------------------------------------------------------------------ a solid blow: a couple of steps, then rest
        if (Only("solid"))
        {
            var r = Reset(); while (r.MoveNext()) yield return null;
            // Knockback is the blow's momentum over the body's mass: 60% of a knockdown is still taken on the feet, so a
            // solid blow here is 90% of one (about 0.65 m/s into a 75 kg body: a couple of steps back).
            Chest(0.9f);
            var w = Watch(6f); while (w.MoveNext()) yield return null;
            Report.Check("solid.stumbles", outcome.Stumbled);
            Report.Check("solid.damped-in-support", support.SawSupport && support.Damped > 0f, $"braced {support.Braced:0.000} m/s, damped {support.Damped:0.000} m/s, left the prism: {support.SawOutside}");
            Report.Check("solid.steps", outcome.Steps >= 1, $"{outcome.Steps} steps");
            Report.Check("solid.caught", outcome.Caught, outcome.Caught ? $"{outcome.Seconds:0.00} s" : Sys<StumbleSystem>().LastStumbleLoss);
            Report.Check("solid.legs-hold", outcome.MinHips > standingHips * 0.6f, $"hips min {outcome.MinHips:0.00} of {standingHips:0.00}");
            // Once it is back on animation, the balance has handed the leg and arm IK chains back: no sole angle or lock
            // left over from the stumble (that left the feet pointed).
            for (float w2 = 0; w2 < 10f && foe.Get<RagdollComponent>().Mode != RagdollMode.Animated; w2 += ScenarioApp.LastDelta) { HoldPlayer(); yield return null; }
            for (int i = 0; i < 3; i++) yield return null;
            var leftover = new List<string>();
            var chains = foe.Get<FabrikChainSourceComponent>().Chains;
            if (chains != null)
                foreach (var c in chains)
                    if (c.EndEffectorBone is "foot.L" or "foot.R" or "hand.L" or "hand.R" && (c.HasTargetRotation && c.EndEffectorBone.StartsWith("foot") || c.Claimed))
                        leftover.Add($"{c.EndEffectorBone} rot {c.HasTargetRotation} claimed {c.Claimed} lock {c.PoseLock:0.00}");
            Report.Check("solid.chains-released", leftover.Count == 0, string.Join("; ", leftover));
        }

        // ------------------------------------------------------------------ a kick to the thigh: steps on, stays up
        if (Only("kick"))
        {
            var r = Reset(); while (r.MoveNext()) yield return null;
            damage.Strike(foe, "thigh.L", new DamageInput { Type = DamageType.Blunt, MassKg = 4f, VelocityMps = 8f, Sharpness = 0f, BaseDamage = 8f, IsMelee = true, IgnoreGuard = true }, new Vector3(1, 0, 0), out _, p);
            // Impact compliance: the struck leg's servos go soft, then stiffen again as the pain fades.
            yield return null; yield return null;
            var rig = foe.Has<ActiveRagdollRigComponent>() ? foe.Get<ActiveRagdollRigComponent>() : default;
            float hipNow = rig.Frequency != null ? rig.Frequency[(int)ActiveRagdollJoint.HipL] : 0f;
            float spineNow = rig.Frequency != null ? rig.Frequency[(int)ActiveRagdollJoint.Spine] : 0f;
            Report.Check("kick.compliance", rig.Frequency != null && spineNow < compliance.BaseFrequency - 0.5f,
                $"spine {spineNow:0.0} Hz, hip.L {hipNow:0.0} Hz (base {compliance.BaseFrequency:0.0})");
            var w = Watch(6f); while (w.MoveNext()) yield return null;
            Report.Check("kick.steps", outcome.Steps >= 1, $"{outcome.Steps} steps");
            Report.Check("kick.stays-up", outcome.Caught || outcome.Seconds >= 5.9f, outcome.Caught ? $"caught after {outcome.Seconds:0.00} s" : Sys<StumbleSystem>().LastStumbleLoss);
        }

        // ------------------------------------------------------------------ the ragdoll key in mid-air, then pressed again:
        // the get-up carries the flight on (along the track: there is a wall close by across it)
        if (Only("air-getup"))
        {
            var r = Reset(); while (r.MoveNext()) yield return null;
            Place(foe, foeSpot + new Vector3(0, 8f, 0), -MathF.PI / 2f);
            ref var launch = ref foe.Get<CombatMovementComponent>();
            launch.Velocity = new Vector3(4f, 3f, 0); launch.Grounded = false; launch.Mode = MovementMode.Airborne;
            reactions.ToggleRagdoll(foe);
            for (float t = 0; t < 0.3f; t += ScenarioApp.LastDelta) { HoldPlayer(); yield return null; }
            var flight = rag.RootBodyVelocity(foe);
            float height = Bone(foe, "hips").Y;
            reactions.ToggleRagdoll(foe);
            yield return null; yield return null;
            var after = foe.Get<CombatMovementComponent>();
            Report.Check("air-getup.momentum", flight.X > 2f && after.Velocity.X > flight.X * 0.7f,
                $"ragdoll {flight.X:0.0} m/s, on feet {after.Velocity.X:0.0} m/s");
            Report.Check("air-getup.in-air", !after.Grounded && MathF.Abs(Pos(foe).Y + 0.95f - height) < 0.5f,
                $"hips {height:0.00}, root {Pos(foe).Y:0.00}, grounded {after.Grounded}");
        }

        // ------------------------------------------------------------------ a knockdown-level blow: keeps stepping, then
        // either catches itself or goes down and gets back up
        if (Only("knockdown"))
        {
            var r = Reset(); while (r.MoveNext()) yield return null;
            Chest(1.15f);
            var w = Watch(6f); while (w.MoveNext()) yield return null;
            Report.Check("knockdown.keeps-stepping", outcome.Steps >= 2, $"{outcome.Steps} steps, {outcome.Travel:0.00} m");
            float back = 0f;
            for (; back < 12f && (foe.Get<RagdollComponent>().Mode != RagdollMode.Animated || foe.Get<CombatMovementComponent>().GettingUp); back += ScenarioApp.LastDelta)
            { HoldPlayer(); yield return null; }
            Report.Check("knockdown.recovers", foe.Get<RagdollComponent>().Mode == RagdollMode.Animated, $"{(outcome.Caught ? "caught" : "got up")} {back:0.0} s later");
        }
    }
}
