using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.AI;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Components.Physics;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Aggressive enemy brains in the Arena, with the brains running (AiSystem active): the armored foe does not let a
/// fighter on the floor off. The player knocked down in front of it gets kicked while it lies there (a beatdown); the bug,
/// its own ally, knocked down next to it gets the same (infighting); and an ally that strikes it becomes its target while
/// still on its feet (a grudge). Every check prints a RESULT line (see <see cref="BeatdownTests"/>).
/// </summary>
[Scenario("beatdown")]
public static class BeatdownScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static Entity Player => Sys<SinglePlayerSystem>().PlayerEntity;
    static Vector3 Pos(Entity e) => e.Get<TransformComponent>().Position.ToFloat();

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 60; i++) yield return null;

        var p = Player;
        var brains = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent>(), (Entity e) => brains.Add(e));
        // The attacker is the one that fights with its fists (it has a kick to reach the floor with); the bug only swipes.
        bool Kicks(Entity e) => Sys<CombatActionSystem>().CurrentWeapon(e) is { } w
            && (w.Moves.Any(m => m.Limb is AttackLimb.FootL or AttackLimb.FootR) || w.PoseGraph.Any(m => m.Limb is AttackLimb.FootL or AttackLimb.FootR));
        Entity foe = brains.OrderByDescending(Kicks).FirstOrDefault(e => e.Get<AiComponent>().Beatdown && e.Get<AiComponent>().Infighting);
        Entity ally = brains.FirstOrDefault(e => e != foe && e.Get<AiComponent>().Team == (foe == Entity.Null ? -1 : foe.Get<AiComponent>().Team));
        Report.Check("foes", p != Entity.Null && foe != Entity.Null && ally != Entity.Null && Kicks(foe), $"{brains.Count} brains, beatdown+infighting foe {foe != Entity.Null} (kicks {foe != Entity.Null && Kicks(foe)}), ally {ally != Entity.Null}");
        if (p == Entity.Null || foe == Entity.Null || ally == Entity.Null) yield break;
        var ai = Sys<AiSystem>();
        var reactions = Sys<HitReactionSystem>();
        Sys<WoundCareSystem>().Enabled = false;

        // The engine holds physics off for its first 10 s: no ragdoll bodies before then. Keep the brains apart meanwhile.
        var start = Pos(p);
        var allyFar = start + new Vector3(0f, 0f, 30f);
        for (float w = 0; w < 10.5f; w += ScenarioApp.LastDelta)
        {
            BalanceScenarios.Place(ally, allyFar, 0f);
            BalanceScenarios.Place(foe, start + new Vector3(0f, 0f, -30f), 0f);
            yield return null;
        }

        // Kicks the foe throws at a target (a blow going out aimed at it: a move chained on from the last one skips the
        // windup), while that target lies on the floor.
        var moves = new List<string>();
        int Watch(Entity target, ref CombatActionState last)
        {
            var a = foe.Get<CombatActionComponent>();
            int started = a.State == CombatActionState.Active && last != CombatActionState.Active && a.StrikeTarget == target ? 1 : 0;
            if (started > 0) { var c = Sys<CombatActionSystem>(); moves.Add(c.LastStrikePick.Name + "/" + c.LastMove.Name + "/" + (Sys<CombatActionSystem>().CurrentWeapon(foe) is { } w && a.ComboIndex >= 0 && a.ComboIndex < w.Moves.Count ? w.Moves[a.ComboIndex].Name : "?")); }
            last = a.State;
            return started;
        }

        // How close the foe's limb sweeps come to a body on the floor (its pelvis), and how low they reach.
        float sweepNear = float.MaxValue, sweepLow = float.MaxValue;
        void Sweep(Entity target)
        {
            var combat = Sys<CombatActionSystem>();
            if (foe.Get<CombatActionComponent>().State != CombatActionState.Active || combat.LastSweeps.Count == 0) return;
            var body = CombatActionSystem.BodyPosition(target, target.Get<TransformComponent>()).ToFloat();
            var (from, to) = combat.LastSweeps[^1];
            Vector3 a = from.ToFloat(), b = to.ToFloat(), ab = b - a;
            float u = ab.LengthSquared() > 1e-8f ? Math.Clamp(Vector3.Dot(body - a, ab) / ab.LengthSquared(), 0f, 1f) : 0f;
            sweepNear = MathF.Min(sweepNear, Vector3.Distance(a + ab * u, body));
            sweepLow = MathF.Min(sweepLow, MathF.Min(a.Y, b.Y) - body.Y);
        }

        bool Upright(Entity e) =>
            !e.Get<HitReactionComponent>().KnockedDown && e.Get<RagdollComponent>().Mode == Asswipe.Shared.Components.Physics.RagdollMode.Animated
            && Sys<CombatActionSystem>().CanStrike(e);

        // What the foe is doing about a target (narration for a failed check).
        string Describe(Entity target)
        {
            var a = foe.Get<CombatActionComponent>();
            var fa = foe.Get<AiComponent>();
            var combat = Sys<CombatActionSystem>();
            float near = combat.NearestOpponent(foe, out var nearest);
            float d = Vector3.Distance(Pos(foe), CombatActionSystem.BodyPosition(target, target.Get<TransformComponent>()).ToFloat());
            var hr = foe.Has<HitReactionComponent>() ? foe.Get<HitReactionComponent>() : default;
            return $"foe: {fa.State} target {(fa.Target == target ? "it" : fa.Target == Entity.Null ? "none" : "other")}, {d:0.00} m from the body, action {a.State} (lockout {a.BlockedLockout:0.00}), "
                + $"can strike {combat.CanStrike(foe)}, knocked down {hr.KnockedDown}, nearest in front {(nearest == target ? "it" : nearest == Entity.Null ? "none" : "other")} {near:0.00} m, timer {fa.AttackTimer:0.00}";
        }

        // ------------------------------------------------------------------ keeping its distance
        // The foe put right in the player's face (0.35 m, centre to centre) steps back to its kept distance and fights from
        // there, instead of standing on top of the player.
        float weaponRange = Sys<WeaponReachSystem>().WeaponRange(foe), tolerance = foe.Get<AiComponent>().SpacingTolerance;
        float keep = weaponRange - tolerance, keepMax = weaponRange + tolerance;
        Report.Info($"foe's weapon range {weaponRange:0.00} m (arm {WeaponReachSystem.ArmLengthOf(foe):0.00} m), spacing +-{tolerance:0.00} m");
        BalanceScenarios.Place(foe, start + new Vector3(0.35f, 0f, 0f), -MathF.PI / 2f);
        int backedBefore = ai.BackingOff;
        float settled = 0f, nearest = float.MaxValue, farthest = 0f, sum = 0f; int n = 0;
        for (float t = 0; t < 3f; t += ScenarioApp.LastDelta)
        {
            BalanceScenarios.Place(p, start, MathF.PI / 2f);
            // Footwork only: its blows held back (they lunge it in and the guard knocks it back, which is not what this checks).
            foe.Get<AiComponent>().AttackTimer = 1f;
            yield return null;
            float d = Vector3.Distance(Pos(foe), Pos(p));
            if (t > 1.5f) { nearest = MathF.Min(nearest, d); farthest = MathF.Max(farthest, d); sum += d; n++; }
            settled = d;
        }
        float mean = n > 0 ? sum / n : 0f;
        Report.Info($"keep distance {keep:0.00}-{keepMax:0.00} m, from 0.35 m: stepped back {ai.BackingOff - backedBefore} frames, {settled:0.00} m off after 3 s (after 1.5 s {nearest:0.00}-{farthest:0.00} m, mean {mean:0.00})");
        Report.Check("keep.backs-off", keep > 0f && ai.BackingOff > backedBefore, $"stepped back {ai.BackingOff - backedBefore} frames");
        // From 2 m out it steps in to the band, and no further.
        BalanceScenarios.Place(foe, start + new Vector3(2f, 0f, 0f), -MathF.PI / 2f);
        float inNear = float.MaxValue, inFar = 0f, inSum = 0f; int inN = 0;
        for (float t = 0; t < 4f; t += ScenarioApp.LastDelta)
        {
            BalanceScenarios.Place(p, start, MathF.PI / 2f);
            // Footwork only: its blows held back (they lunge it in and the guard knocks it back, which is not what this checks).
            foe.Get<AiComponent>().AttackTimer = 1f;
            yield return null;
            float d = Vector3.Distance(Pos(foe), Pos(p));
            if (t > 2.5f) { inNear = MathF.Min(inNear, d); inFar = MathF.Max(inFar, d); inSum += d; inN++; }
        }
        float inMean = inN > 0 ? inSum / inN : 0f;
        Report.Info($"from 2 m: after 2.5 s {inNear:0.00}-{inFar:0.00} m, mean {inMean:0.00}");
        Report.Check("keep.steps-in", inMean > keep - 0.1f && inMean < keepMax + 0.2f && inNear > 0.45f, $"mean {inMean:0.00} m ({inNear:0.00}-{inFar:0.00}) after 2.5 s (band {keep:0.00}-{keepMax:0.00})");
        Report.Check("keep.distance", mean > keep - 0.1f && mean < keepMax + 0.2f && nearest > 0.45f, $"mean {mean:0.00} m ({nearest:0.00}-{farthest:0.00}) after 1.5 s (band {keep:0.00}-{keepMax:0.00})");

        // ------------------------------------------------------------------ the player put down in front of the foe
        // The foe stands 2.5 m off, facing the player, who goes down and is held there (out cold).
        BalanceScenarios.Place(foe, start + new Vector3(2.5f, 0f, 0f), -MathF.PI / 2f);
        for (int i = 0; i < 3; i++) yield return null;
        bool down = reactions.KnockDown(p, 0.05f);
        if (down) p.Get<HitReactionComponent>().HeldDown = true;
        Report.Info($"player knocked down {down}");
        int hitsBefore = ai.BeatdownHits.Count;
        int kicks = 0; bool targeted = false; float closest = float.MaxValue;
        var last = CombatActionState.Idle;
        for (float t = 0; t < 7f; t += ScenarioApp.LastDelta)
        {
            yield return null;
            if (!CombatActionSystem.IsDown(p)) continue;
            Sweep(p);
            targeted |= foe.Get<AiComponent>().Target == p;
            kicks += Watch(p, ref last);
            if ((int)(t / 1f) != (int)((t + ScenarioApp.LastDelta) / 1f)) Report.Info(Describe(p));
            closest = MathF.Min(closest, Vector3.Distance(Pos(foe), CombatActionSystem.BodyPosition(p, p.Get<TransformComponent>()).ToFloat()));
        }
        int landed = ai.BeatdownHits.Skip(hitsBefore).Count(h => h.Attacker == foe && h.Target == p);
        Report.Info($"kick sweeps: nearest {sweepNear:0.00} m to the pelvis, lowest {sweepLow:0.00} m above it; moves {string.Join(' ', moves)}");
        moves.Clear();
        sweepNear = sweepLow = float.MaxValue;
        Report.Info($"player on the floor: foe targeted it {targeted}, came within {closest:0.00} m, started {kicks} kicks at it, {landed} landed");
        Report.Check("player.targeted", down && targeted, $"knocked down {down}, foe's target {(targeted ? "the player" : "not the player")}");
        Report.Check("player.closes-in", closest < 1.6f, $"closest {closest:0.00} m to the body");
        Report.Check("player.kicked", kicks >= 2, $"{kicks} kicks started at the body on the floor");
        Report.Check("player.lands", landed >= 1, $"{landed} kicks landed on the body on the floor");

        // ------------------------------------------------------------------ an ally put down next to the foe
        // Both far from the player (out of its sight): the ally goes down 2.5 m in front of the foe and is held there.
        // The foe back on its feet first (a ragdoll isn't moved by placing the rig): it shouldn't go over at all, standing
        // off the body, but if it did it gets up on its own.
        bool foeWentDown = !Upright(foe);
        for (float t = 0; t < 15f && !Upright(foe); t += ScenarioApp.LastDelta) yield return null;
        Report.Info($"foe went over beating the player {foeWentDown}, up again {Upright(foe)}");
        Report.Check("player.stays-up", !foeWentDown, "the foe went over standing over the body");
        // Only the foe is moved (the ally has stood there since before the ragdolls came on; moving a rig with its ragdoll
        // bodies about tears them apart).
        var allyAt = Pos(ally);
        BalanceScenarios.Place(foe, allyAt + new Vector3(2.5f, 0f, 0f), -MathF.PI / 2f);
        for (int i = 0; i < 3; i++) yield return null;
        bool allyDown = reactions.KnockDown(ally, 0.05f);
        if (allyDown) ally.Get<HitReactionComponent>().HeldDown = true;
        hitsBefore = ai.BeatdownHits.Count;
        int allyKicks = 0; bool allyTargeted = false;
        last = CombatActionState.Idle;
        for (float t = 0; t < 7f; t += ScenarioApp.LastDelta)
        {
            yield return null;
            if (!CombatActionSystem.IsDown(ally)) continue;
            allyTargeted |= foe.Get<AiComponent>().Target == ally;
            allyKicks += Watch(ally, ref last);
            Sweep(ally);
            if ((int)(t / 1f) != (int)((t + ScenarioApp.LastDelta) / 1f)) Report.Info(Describe(ally));
        }
        int allyLanded = ai.BeatdownHits.Skip(hitsBefore).Count(h => h.Attacker == foe && h.Target == ally);
        Report.Info($"kick sweeps: nearest {sweepNear:0.00} m to the pelvis, lowest {sweepLow:0.00} m above it");
        Report.Info($"ally on the floor: foe targeted it {allyTargeted}, started {allyKicks} kicks at it, {allyLanded} landed");
        Report.Check("ally.targeted", allyDown && allyTargeted, $"knocked down {allyDown}, foe's target {(allyTargeted ? "the ally" : "not the ally")}");
        // A landed kick can send the lighter bug flying out of reach, which ends the beatdown: one that landed counts.
        Report.Check("ally.kicked", allyKicks >= 1 || allyLanded >= 1, $"{allyKicks} kicks started at the ally on the floor, {allyLanded} landed");

        // ------------------------------------------------------------------ an ally that strikes it
        // The ally back on its feet strikes the foe: the foe takes a grudge and goes for it while it stands.
        ally.Get<HitReactionComponent>().HeldDown = false;
        for (float t = 0; t < 12f && (ally.Get<HitReactionComponent>().KnockedDown || CombatActionSystem.IsDown(ally)); t += ScenarioApp.LastDelta) yield return null;
        bool allyUp = !ally.Get<HitReactionComponent>().KnockedDown && !CombatActionSystem.IsDown(ally);
        // Kicked while down, the ally holds a grudge against the foe and may well hit back as it gets up (and the foe one
        // against it): that is the grudge at work, not the beatdown. Both are let go here, to see the foe leave it be.
        bool payback = ai.GrudgesTaken.Any(g => g.Victim == foe && g.Attacker == ally);
        Report.Info($"ally struck back as it got up {payback}");
        foe.Get<AiComponent>().Grudges?.Clear();
        ally.Get<AiComponent>().Grudges?.Clear();
        ally.Get<AiComponent>().Memory?.RemoveAll(m => m.Entity == foe);
        int grudgesBefore = ai.GrudgesTaken.Count;
        for (float t = 0; t < 1f; t += ScenarioApp.LastDelta) yield return null;
        bool ignoredStanding = foe.Get<AiComponent>().Target != ally;
        // The grudge: the ally healed (the beating may have left it dying) and put back in front of the foe.
        // The foe too (other brains in the arena may have knocked it down in the meantime).
        BalanceScenarios.Heal(ally);
        BalanceScenarios.Heal(foe);
        for (float t = 0; t < 12f && !(Upright(ally) && Upright(foe)); t += ScenarioApp.LastDelta) yield return null;
        Report.Info($"ally healed and up {Upright(ally)}, {Vector3.Distance(Pos(foe), Pos(ally)):0.00} m from the foe");
        if (Vector3.Distance(Pos(foe), Pos(ally)) > 3f) { BalanceScenarios.Place(foe, Pos(ally) + new Vector3(1.5f, 0f, 0f), -MathF.PI / 2f); yield return null; }
        ai.Provoke(foe, ally);
        bool ignoredStandingClean = ignoredStanding || ai.GrudgesTaken.Skip(grudgesBefore).Any(g => g.Victim == foe && g.Attacker == ally);
        bool grudge = ai.GrudgesTaken.Skip(grudgesBefore).Any(g => g.Victim == foe && g.Attacker == ally);
        bool turned = false;
        for (float t = 0; t < 3f && !turned; t += ScenarioApp.LastDelta)
        {
            yield return null;
            if ((int)(t / 1f) != (int)((t + ScenarioApp.LastDelta) / 1f)) Report.Info(Describe(ally));
            // It goes for the ally: its target, or (with the player or other brains nearer) the ally held in mind with the grudge.
            var fa = foe.Get<AiComponent>();
            turned = !CombatActionSystem.IsDown(ally) && (fa.Target == ally || (fa.Grudges?.Any(g => g.Entity == ally) ?? false) && (fa.Memory?.Any(m => m.Entity == ally) ?? false));
        }
        Report.Info($"ally up {allyUp}, foe left it be once up {ignoredStanding}, grudge {grudge}, foe turned on it {turned}");
        Report.Check("ally.spared-when-up", allyUp && ignoredStandingClean, $"ally up {allyUp}, foe's target the ally {!ignoredStanding} (with no new grudge)");
        Report.Check("grudge.turns", grudge && turned, $"grudge {grudge}, foe went for the ally standing {turned}");
    }
}
