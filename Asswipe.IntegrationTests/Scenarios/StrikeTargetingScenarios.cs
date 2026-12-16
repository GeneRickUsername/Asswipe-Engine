using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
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
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Targeted strikes in the Arena: Auto target finds each fist strike's vital spot (high, middle or low) within its
/// sphere of influence on a real body; a press picks the best-fitting strike of the band it wants from the pool (falling
/// back from middle to high, then low); and the striking hand's IK converges on the foe's vital spot plus the strike's
/// offset. Every check prints a RESULT line (see <see cref="StrikeTargetingTests"/>).
/// </summary>
public static class StrikeTargetingScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static Entity Player => Sys<SinglePlayerSystem>().PlayerEntity;
    static Vector3 Pos(Entity e) => e.Get<TransformComponent>().Position.ToFloat();

    static void Place(Entity e, Vector3 at, float yaw)
    {
        ref var t = ref e.Get<TransformComponent>();
        t.Position = new Vector3D<double>(at.X, at.Y, at.Z);
        t.Rotation = CombatMovementSystem.Orientation(Vector3.UnitY, yaw);
        ref var m = ref e.Get<CombatMovementComponent>();
        m.Velocity = Vector3.Zero; m.Yaw = yaw; m.Maneuver = Maneuver.None;
        if (e.Has<AimComponent>()) e.Get<AimComponent>().Yaw = yaw;
        if (!e.Has<TransformDirtyComponent>()) e.Add(new TransformDirtyComponent());
    }

    static AttackDefinition Variant(AttackDefinition of, string name, string aim, Vector3 offset = default) => new()
    {
        Name = name, Stage = PoseStage.Strike, Pose = of.Pose, Legs = of.Legs, Limb = of.Limb, Aim = aim, StrikeOffset = offset,
        Time = of.Time, Hold = of.Hold, Lunge = of.Lunge, SpeedScale = of.SpeedScale, DamageScale = of.DamageScale,
        Power = of.Power, BindTime = of.BindTime, BodyShare = of.BodyShare, Next = new List<string>(),
    };

    static string V(Vector3 v) => $"({v.X:0.000}, {v.Y:0.000}, {v.Z:0.000})";

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 60; i++) yield return null;

        var p = Player;
        Entity foe = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent>(), (Entity e) => { if (foe == Entity.Null) foe = e; });
        Report.Check("foe", p != Entity.Null && foe != Entity.Null);
        if (foe == Entity.Null || p == Entity.Null) yield break;
        foe.Remove<AiComponent>();
        Sys<WoundCareSystem>().Enabled = false;

        var combat = Sys<CombatActionSystem>();
        var w = combat.CurrentWeapon(p);
        Report.Check("fists", w is { IsPoseGraph: true }, w?.ID ?? "no weapon");
        if (w is not { IsPoseGraph: true }) yield break;
        w.ResolveGraph();

        // The player faces +X with the foe 0.8 m in front, squared up: in reach of the fists.
        var spot = Pos(p);
        float yaw = MathF.PI / 2f;
        var ahead = Vector3.Transform(Vector3.UnitZ, CombatMovementSystem.Orientation(Vector3.UnitY, yaw));
        var foeSpot = spot + ahead * 0.8f;
        void Hold()
        {
            Place(p, spot, yaw);
            Place(foe, foeSpot, yaw + MathF.PI);
            foe.Get<CombatActionComponent>().Intent = default;
        }
        for (float t = 0; t < 2f; t += ScenarioApp.LastDelta) { Hold(); yield return null; }

        // ------------------------------------------------------------------ Auto target on the real bodies
        int found = 0, consistent = 0, inSphere = 0, hands = 0;
        foreach (var node in w.PoseGraph)
        {
            if (node is not { Stage: PoseStage.Strike, Kind: MoveKind.Strike }) continue;
            bool isHand = node.Limb is AttackLimb.HandL or AttackLimb.HandR;
            if (isHand) hands++;
            if (!combat.AutoTarget(p, node, foe, out var r)) { Report.Info($"auto target {node.Name}: nothing within {combat.AutoTargetRadius:0.00} m"); continue; }
            if (isHand) found++;
            if (r.Band == TargetBands.SpotBand(r.Spot)) consistent++;
            if (r.Distance <= combat.AutoTargetRadius + 1e-4f && r.Offset.Z == 0f && r.Offset.Length() <= combat.AutoTargetRadius + 1e-3f) inSphere++;
            Report.Info($"auto target {node.Name} ({node.Limb}): {r.Spot} ({r.Band}), {r.Distance:0.000} m from the tip, offset {V(r.Offset)} (authored aim {node.Aim ?? "-"})");
        }
        Report.Check("autotarget.found", hands > 0 && found == hands, $"{found} of {hands} hand strikes found a vital spot in their sphere");
        Report.Check("autotarget.band", found > 0 && consistent >= found, $"{consistent} of {found} bands match their spot");
        Report.Check("autotarget.sphere", found > 0 && inSphere >= found, $"{inSphere} of {found} within the sphere, offsets across and up only");

        // ------------------------------------------------------------------ best fit by band, with fallback
        var jab = w.PoseNode("Jab");
        Report.Check("jab", jab != null);
        if (jab == null) yield break;
        var high = Variant(jab, "TestHighJab", "Jaw");
        var mid = Variant(jab, "TestBodyJab", "SolarPlexus", new Vector3(0.04f, 0.06f, 0f));
        // Middle too, but its offset puts the blow 0.5 m off the line its pose throws: a poor fit.
        var midPoor = Variant(jab, "TestBodyJabPoor", "Ribs", new Vector3(0f, 0.5f, 0f));
        var low = Variant(jab, "TestLowJab", "Groin");
        var added = new[] { high, mid, midPoor, low };
        w.PoseGraph.AddRange(added);
        int I(AttackDefinition n) => w.PoseIndex(n.Name);
        string Pick(AttackHeight want, params AttackDefinition[] pool)
        {
            int i = combat.PickMove(p, w, pool.Select(I).ToList(), MoveInput.Light, MoveDirection.Neutral, want);
            return i < 0 ? "none" : w.PoseGraph[i].Name;
        }
        string all = Pick(AttackHeight.Mid, high, midPoor, mid, low);
        Report.Info($"mid from all: {all} (misfit {combat.LastStrikePick.Misfit:0.000} m, {combat.LastStrikePick.Tied} tied); poor mid misfit {combat.StrikeMisfit(p, midPoor, foe):0.000} m, good {combat.StrikeMisfit(p, mid, foe):0.000} m");
        Report.Check("pick.mid", all == mid.Name, $"wanted middle, picked {all}");
        Report.Check("pick.best-fit", all == mid.Name && combat.StrikeMisfit(p, mid, foe) < combat.StrikeMisfit(p, midPoor, foe), $"picked {all}");
        string hi = Pick(AttackHeight.High, high, mid, low);
        Report.Check("pick.high", hi == high.Name, $"wanted high, picked {hi}");
        string lo = Pick(AttackHeight.Low, high, mid, low);
        Report.Check("pick.low", lo == low.Name, $"wanted low, picked {lo}");
        string fbHigh = Pick(AttackHeight.Mid, high, low);
        Report.Check("pick.mid-falls-back-high", fbHigh == high.Name && combat.LastStrikePick.Band == AttackHeight.High, $"no middle strike: picked {fbHigh} ({combat.LastStrikePick.Band})");
        string fbLow = Pick(AttackHeight.Mid, low);
        string fbLow2 = Pick(AttackHeight.Mid, low, low);
        Report.Check("pick.mid-falls-back-low", fbLow == low.Name && fbLow2 == low.Name && combat.LastStrikePick.Band == AttackHeight.Low, $"only low: picked {fbLow2} ({combat.LastStrikePick.Band})");

        // ------------------------------------------------------------------ a press picks by the band it wants
        foreach (var g in w.PoseGraph)
            if (g.Stage == PoseStage.Guard) g.Next.AddRange(added.Select(n => n.Name));
        w.InvalidateGraph();
        float oldShift = combat.MaxAimShift, oldSlack = combat.AimReachSlack;
        combat.MaxAimShift = 2f; combat.AimReachSlack = 3f; // the exact aim check below: nothing clamped
        Hold(); yield return null;
        {
            ref var act = ref p.Get<CombatActionComponent>();
            act.Intent.Attack = true;
            act.Intent.TargetHeight = AttackHeight.Mid;
        }

        var hand = AttackAnimationSystem.EffectorBone(mid.Limb);
        var bones = new Dictionary<string, Entity>(StringComparer.Ordinal);
        SkeletonHierarchy.BuildBoneNameMap(p, bones);
        float aimError = float.MaxValue, bestHand = float.MaxValue, posedOff = 0f;
        bool aimed = false, struck = false;
        string moved = string.Empty;
        for (float t = 0; t < 2.5f; t += ScenarioApp.LastDelta)
        {
            Place(foe, foeSpot, yaw + MathF.PI);
            foe.Get<CombatActionComponent>().Intent = default;
            Place(p, spot, yaw);
            yield return null;
            var a = p.Get<CombatActionComponent>();
            if (moved.Length == 0 && a.State != CombatActionState.Idle) moved = combat.LastMove.Name;
            if (a.State != CombatActionState.Active && !(struck && a.State == CombatActionState.Recovery && a.StateTime < a.StateLength * AttackAnimationSystem.FollowHold))
            {
                if (struck && a.State == CombatActionState.Idle) break;
                continue;
            }
            struck = true;
            var aim = combat.LastAim;
            if (aim.Attacker != p || a.AimBone == null) continue;
            var rot = p.Get<TransformComponent>().Rotation;
            Vector3 goal = aim.Point.ToFloat() + Vector3.Transform(mid.StrikeOffset, rot);
            Vector3 aimedTo = aim.PosedTip.ToFloat() + Vector3.Transform(a.AimOffset, rot);
            aimError = MathF.Min(aimError, Vector3.Distance(aimedTo, goal));
            posedOff = MathF.Max(posedOff, Vector3.Distance(aim.PosedTip.ToFloat(), goal));
            aimed = true;
            if (bones.TryGetValue(hand, out var hb))
                bestHand = MathF.Min(bestHand, Vector3.Distance(SkeletonHierarchy.ComputeWorldMatrix(hb).GetTranslation().ToFloat(), goal));
        }
        combat.MaxAimShift = oldShift; combat.AimReachSlack = oldSlack;
        Report.Info($"press (middle): moved into {moved}, aimed {aimed} at {combat.LastAim.Spot}, aim error {aimError:0.000} m, posed tip {posedOff:0.000} m off the goal, {hand} closest {bestHand:0.000} m");
        Report.Check("press.mid", moved == mid.Name, $"pressed for middle, threw {moved}");
        Report.Check("aim.offset", aimed && aimError < 0.01f, $"IK target {aimError:0.000} m from the vital spot plus offset");
        Report.Check("aim.converges", aimed && bestHand < 0.15f && bestHand < posedOff, $"{hand} came within {bestHand:0.000} m of the goal (posed tip {posedOff:0.000} m off)");
    }
}
