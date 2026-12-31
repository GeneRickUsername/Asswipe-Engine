using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Targeted strikes in the Arena: a press picks from the pool by distance, then band (one band away, then two, when the
/// wanted one has none), drawing from the fighter's shared random (the same seed draws the same picks); and a strike pose
/// whose limbs were captured in the editor (here a two-handed clap) converges every one of them on the foe's vital spot
/// plus its offset, and sweeps each as a hitting limb. Every check prints a RESULT line (see <see cref="StrikeTargetingTests"/>).
/// </summary>
[Scenario("strike-targeting")]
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

    static AttackDefinition Variant(AttackDefinition of, string name, string? aim, string? pose = null) => new()
    {
        Name = name,
        Stage = PoseStage.Strike,
        Pose = pose ?? of.Pose.Id!,
        Limb = of.Limb,
        Aim = aim,
        Time = of.Time,
        Hold = of.Hold,
        SpeedScale = of.SpeedScale,
        DamageScale = of.DamageScale,
        Power = of.Power,
        Zone = of.Zone,
        BodyShare = of.BodyShare,
        Next = new List<string>(),
    };

    static string V(Vector3 v) => $"({v.X:0.000}, {v.Y:0.000}, {v.Z:0.000})";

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

        var jab = w.PoseNode("Jab");
        var jabPose = ScenarioApp.C.PrototypeManager.TryIndex<PosePrototype>("Atk_Jab");
        Report.Check("jab", jab != null && jabPose != null);
        if (jab == null || jabPose == null) yield break;
        var poses = Sys<PoseCache>();
        // Strike poses as the editor saves them: the jab's bones with a captured strike.
        string StrikePose(string id, AttackHeight band, float distance, params (string Bone, Vector3 Offset)[] limbs)
        {
            var pose = new PosePrototype { ID = id, Skeleton = jabPose.Skeleton, BlendDuration = jabPose.BlendDuration, HandL = jabPose.HandL, HandR = jabPose.HandR };
            pose.Bones.AddRange(jabPose.Bones);
            pose.Effectors.AddRange(jabPose.Effectors);
            pose.Strike = new PoseStrike { Band = band, Distance = distance };
            foreach (var (bone, off) in limbs) pose.Strike.Effectors.Add(new PoseStrikeEffector { Bone = bone, Offset = off });
            poses.Register(pose);
            return id;
        }

        // ------------------------------------------------------------------ band, fallback and the shared random
        var high = Variant(jab, "TestHighJab", "Jaw");
        var midA = Variant(jab, "TestBodyJabA", "SolarPlexus");
        var midB = Variant(jab, "TestBodyJabB", "Ribs");
        var low = Variant(jab, "TestLowJab", "Groin");
        // Distance first: a high strike made for 0.8 m and a middle one made for 1.6 m.
        var nearHigh = Variant(jab, "TestNearHigh", null, StrikePose("Test_NearHigh", AttackHeight.High, 0.8f, ("hand.L", Vector3.Zero)));
        var farMid = Variant(jab, "TestFarMid", null, StrikePose("Test_FarMid", AttackHeight.Mid, 1.6f, ("hand.L", Vector3.Zero)));
        // The clap: both hands land it, each a little to its own side of the solar plexus.
        var clapL = new Vector3(0.06f, 0.02f, 0f);
        var clapR = new Vector3(-0.06f, 0.02f, 0f);
        var clap = Variant(jab, "TestClap", null, StrikePose("Test_Clap", AttackHeight.Mid, 0f, ("hand.L", clapL), ("hand.R", clapR)));
        var added = new[] { high, midA, midB, low, nearHigh, farMid, clap };
        w.PoseGraph.AddRange(added);
        int I(AttackDefinition n) => w.PoseIndex(n.Name);
        HashSet<string> Picks(AttackHeight? want, int times, params AttackDefinition[] pool)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int k = 0; k < times; k++)
            {
                int i = combat.PickMove(p, w, pool.Select(I).ToList(), MoveInput.Light, MoveDirection.Neutral, want);
                seen.Add(i < 0 ? "none" : w.PoseGraph[i].Name);
            }
            return seen;
        }
        string S(HashSet<string> set) => string.Join(",", set.OrderBy(x => x));
        var mid = Picks(AttackHeight.Mid, 40, high, midA, midB, low);
        Report.Check("pick.mid", mid.SetEquals(new[] { midA.Name, midB.Name }), $"wanted middle: drew {S(mid)}");
        var hi = Picks(AttackHeight.High, 20, high, midA, midB, low);
        Report.Check("pick.high", hi.SetEquals(new[] { high.Name }), $"wanted high: drew {S(hi)}");
        var lo = Picks(AttackHeight.Low, 20, high, midA, midB, low);
        Report.Check("pick.low", lo.SetEquals(new[] { low.Name }), $"wanted low: drew {S(lo)}");
        var oneAway = Picks(AttackHeight.Mid, 40, high, low);
        Report.Check("pick.one-band-away", oneAway.SetEquals(new[] { high.Name, low.Name }), $"no middle: drew {S(oneAway)}");
        var nearer = Picks(AttackHeight.High, 20, midA, low);
        Report.Check("pick.one-before-two", nearer.SetEquals(new[] { midA.Name }), $"no high: drew {S(nearer)}");
        var twoAway = Picks(AttackHeight.High, 20, low, low);
        Report.Check("pick.two-bands-away", twoAway.SetEquals(new[] { low.Name }), $"only low for a high: drew {S(twoAway)}");

        // The same seed draws the same picks (what lets the server replicate a pick by its seed alone).
        List<string> Sequence(uint seed)
        {
            p.Get<CombatActionComponent>().Random = new SharedRandom(seed);
            var list = new List<string>();
            for (int k = 0; k < 24; k++)
                list.Add(w.PoseGraph[combat.PickMove(p, w, new[] { I(midA), I(midB) }.ToList(), MoveInput.Light, MoveDirection.Neutral, AttackHeight.Mid)].Name);
            return list;
        }
        var seqA = Sequence(1234u); var seqB = Sequence(1234u); var seqC = Sequence(98765u);
        Report.Check("random.replays", seqA.SequenceEqual(seqB) && seqA.Distinct().Count() == 2, $"seed 1234 twice: {string.Join("", seqA.Select(x => x[^1]))} / {string.Join("", seqB.Select(x => x[^1]))}");
        Report.Info($"seed 98765: {string.Join("", seqC.Select(x => x[^1]))}");

        // Distance first: at 0.8 m the strike made for 0.8 m is taken over the one of the wanted band made for 1.6 m.
        var byDist = Picks(AttackHeight.Mid, 10, nearHigh, farMid);
        Report.Check("pick.distance-first", byDist.SetEquals(new[] { nearHigh.Name }), $"foe at 0.8 m, wanted middle: drew {S(byDist)} ({combat.LastStrikePick.ByDistance} fit the distance)");
        // Out at 1.6 m the far one fits instead.
        for (float t = 0; t < 0.1f; t += ScenarioApp.LastDelta) { Place(p, spot, yaw); Place(foe, spot + ahead * 1.6f, yaw + MathF.PI); yield return null; }
        var byDistFar = Picks(AttackHeight.High, 10, nearHigh, farMid);
        Report.Check("pick.distance-far", byDistFar.SetEquals(new[] { farMid.Name }), $"foe at 1.6 m, wanted high: drew {S(byDistFar)}");
        for (float t = 0; t < 0.3f; t += ScenarioApp.LastDelta) { Hold(); yield return null; }

        // ------------------------------------------------------------------ no band asked for: the closest vital spot
        // With no target height the strike goes to the band of the strike point the foe's nearest vital spot is closest
        // to, and aims at that spot. Raised a metre the foe's legs are by the high point; sunk a metre its head is by the low.
        (AttackHeight Band, string Spot, HashSet<string> Drawn, string? Auto) Auto()
        {
            combat.ClosestVital(p, foe, out var band, out var spotName, out _);
            var drawn = Picks(null, 20, high, midA, midB, low);
            return (band, spotName, drawn, p.Get<CombatActionComponent>().AutoSpot);
        }
        HashSet<string> Expect(AttackHeight band) => band switch
        {
            AttackHeight.High => new HashSet<string> { high.Name },
            AttackHeight.Low => new HashSet<string> { low.Name },
            _ => new HashSet<string> { midA.Name, midB.Name },
        };
        var standing = Auto();
        for (float t = 0; t < 0.1f; t += ScenarioApp.LastDelta) { Place(p, spot, yaw); Place(foe, foeSpot + Vector3.UnitY, yaw + MathF.PI); yield return null; }
        var raised = Auto();
        // The foe cannot be sunk into the ground (it is pushed back up), so the fighter is raised a metre instead: same relative height.
        for (float t = 0; t < 0.1f; t += ScenarioApp.LastDelta) { Place(p, spot + Vector3.UnitY, yaw); Place(foe, foeSpot, yaw + MathF.PI); yield return null; }
        var sunk = Auto();
        for (float t = 0; t < 0.3f; t += ScenarioApp.LastDelta) { Hold(); yield return null; }
        Report.Info($"closest vital: standing {standing.Spot} ({standing.Band}) drew {S(standing.Drawn)}; raised {raised.Spot} ({raised.Band}); sunk {sunk.Spot} ({sunk.Band})");
        Report.Check("closest.band", standing.Drawn.SetEquals(Expect(standing.Band)) && raised.Drawn.SetEquals(Expect(raised.Band)) && sunk.Drawn.SetEquals(Expect(sunk.Band)),
            $"drew {S(standing.Drawn)} / {S(raised.Drawn)} / {S(sunk.Drawn)} for {standing.Band} / {raised.Band} / {sunk.Band}");
        Report.Check("closest.follows-body", raised.Band == AttackHeight.High && sunk.Band == AttackHeight.Low, $"raised {raised.Band}, sunk {sunk.Band}");
        Report.Check("closest.spot", standing.Auto == standing.Spot && raised.Auto == raised.Spot && sunk.Auto == sunk.Spot, $"aims {standing.Auto}/{raised.Auto}/{sunk.Auto} for {standing.Spot}/{raised.Spot}/{sunk.Spot}");
        var asked = Picks(AttackHeight.Mid, 1, high, midA, midB, low);
        Report.Check("closest.only-when-unasked", p.Get<CombatActionComponent>().AutoSpot == null, $"asked for middle, matched {p.Get<CombatActionComponent>().AutoSpot ?? "nothing"}");

        // ------------------------------------------------------------------ a press: the clap, both hands on the spot
        foreach (var g in w.PoseGraph)
            if (g.Stage == PoseStage.Guard) g.Next.Add(clap.Name);
        w.InvalidateGraph();
        Hold(); yield return null;
        {
            ref var act = ref p.Get<CombatActionComponent>();
            act.Intent.Attack = true;
            act.Intent.TargetHeight = AttackHeight.Mid;
        }

        var bones = new Dictionary<string, Entity>(StringComparer.Ordinal);
        SkeletonHierarchy.BuildBoneNameMap(p, bones);
        float bestL = float.MaxValue, bestR = float.MaxValue;
        bool aimed = false, struck = false;
        string moved = string.Empty, spotName = string.Empty;
        var swept = new HashSet<string>(StringComparer.Ordinal);
        for (float t = 0; t < 2.5f; t += ScenarioApp.LastDelta)
        {
            Hold();
            yield return null;
            var a = p.Get<CombatActionComponent>();
            if (moved.Length == 0 && a.State != CombatActionState.Idle) moved = combat.LastMove.Name;
            if (a.State == CombatActionState.Active) foreach (var b in combat.LastStrikeBones) swept.Add(b);
            if (a.State != CombatActionState.Active && !(struck && a.State == CombatActionState.Recovery && a.StateTime < a.StateLength * AttackAnimationSystem.FollowHold))
            {
                if (struck && a.State == CombatActionState.Idle) break;
                continue;
            }
            struck = true;
            if (!a.PoseAim) continue;
            aimed = true;
            spotName = a.AimBone ?? "";
            var rot = p.Get<TransformComponent>().Rotation;
            Vector3 goalL = a.AimPoint.ToFloat() + Vector3.Transform(clapL, rot), goalR = a.AimPoint.ToFloat() + Vector3.Transform(clapR, rot);
            if (bones.TryGetValue("hand.L", out var hl)) bestL = MathF.Min(bestL, Vector3.Distance(SkeletonHierarchy.ComputeWorldMatrix(hl).GetTranslation().ToFloat(), goalL));
            if (bones.TryGetValue("hand.R", out var hr)) bestR = MathF.Min(bestR, Vector3.Distance(SkeletonHierarchy.ComputeWorldMatrix(hr).GetTranslation().ToFloat(), goalR));
        }
        Report.Info($"press (middle): threw {moved}, aimed {aimed} at {spotName}, swept {string.Join("+", swept)}, hand.L {bestL:0.000} m and hand.R {bestR:0.000} m from their goals");
        Report.Check("press.clap", moved == clap.Name, $"pressed for middle, threw {moved}");
        Report.Check("aim.spot", aimed && spotName == "SolarPlexus", $"aimed {aimed} at {spotName}");
        Report.Check("aim.both-hands", bestL < 0.15f && bestR < 0.15f, $"hand.L {bestL:0.000} m, hand.R {bestR:0.000} m from the spot plus their offsets");
        Report.Check("sweep.both-hands", swept.Contains("hand.L") && swept.Contains("hand.R"), $"swept {string.Join("+", swept)}");
        // The debug overlay's sweeps layer draws these: every cast is recorded with its radius, stamped with the combat clock.
        bool recorded = combat.RecentSweeps.Count > 0 && combat.RecentSweeps.TrueForAll(r => r.Radius > 0f && r.Time <= combat.SweepClock);
        Report.Check("sweep.recorded", recorded, $"{combat.RecentSweeps.Count} sweeps recorded with radius and time");
    }
}
