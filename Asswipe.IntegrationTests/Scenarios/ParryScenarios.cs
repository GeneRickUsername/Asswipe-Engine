using Asswipe.Shared.Components.Hands;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Diagnostics;
using Asswipe.Client.Systems.Inventory;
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
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;
using Asswipe.Client.Systems.Animation;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Blocks and parries in the Arena. First the pure parts: the block poses in the fists' and the sword's graphs and which
/// one the defence picks for a blow's height and side; the weapons' second-order springs (a heavy weapon comes back slower,
/// the knock is clamped, the system is stable at any frame time); the parry's timing and exchange; the zones and what each
/// side of a clash does to the other. Then in play: the foe throws a cross at the player, who parries it on their own (no
/// bind, no frozen fighters): the foe's fist is knocked off its line and can't strike again until it is back, the player's
/// riposte window opens, nobody is staggered. The foe's strike locks the spot it goes for in the world. Last, both with
/// swords. Every check prints a RESULT line (see <see cref="ParryTests"/>).
/// </summary>
public static class ParryScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static Entity Player => Sys<SinglePlayerSystem>().PlayerEntity;
    static Vector3 Pos(Entity e) => e.Get<TransformComponent>().Position.ToFloat();
    static string V(Vector3 v) => $"({v.X:0.00}, {v.Y:0.00}, {v.Z:0.00})";

    static WeaponOffset Tuned(WeaponSpringProfile profile)
    {
        var o = new WeaponOffset();
        o.Tune(profile);
        return o;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var combat = Sys<CombatActionSystem>();
        var hands = Sys<HandsSystem>();
        var wield = Sys<WieldSystem>();

        // ------------------------------------------------------------------ block poses in the graphs
        var fists = combat.Proto.TryIndex<CombatWeaponPrototype>("Fists");
        var sword = combat.Proto.TryIndex<CombatWeaponPrototype>("Sword");
        fists?.ResolveGraph(); sword?.ResolveGraph();
        int fistBlocks = fists?.BlockIndices().Count() ?? 0, swordBlocks = sword?.BlockIndices().Count() ?? 0;
        Report.Check("blocks.in-graph", fistBlocks == 6 && swordBlocks == 3, $"fists {fistBlocks} block poses, sword {swordBlocks}");
        if (fists == null || sword == null) yield break;
        string Pick(CombatWeaponPrototype w, AttackHeight want, float side, int busy)
        {
            var random = new SharedRandom { Seed = 12345u };
            int i = Sys<BlockSystem>().SelectBlock(w, want, side, busy, ref random, out var used);
            return i < 0 ? "none" : $"{w.PoseGraph[i].Name}/{used}";
        }
        string highL = Pick(fists, AttackHeight.High, 1f, 0), midR = Pick(fists, AttackHeight.Mid, -1f, 0), lowL = Pick(fists, AttackHeight.Low, 1f, 0);
        Report.Info($"fists: high on the left {highL}, mid on the right {midR}, low on the left {lowL}");
        Report.Check("blocks.by-height", highL == "BlockHighL/High" && midR == "BlockMidR/Mid" && lowL == "BlockLowL/Low", $"{highL}, {midR}, {lowL}");
        string busyArm = Pick(fists, AttackHeight.High, 1f, BlockSystem.BusyArmL);
        Report.Check("blocks.busy-side", busyArm == "BlockHighR/High", $"left arm busy, a high blow on the left: {busyArm}");
        string legsBusy = Pick(fists, AttackHeight.Low, 1f, BlockSystem.BusyLegL | BlockSystem.BusyLegR);
        string armsBusy = Pick(fists, AttackHeight.High, 1f, BlockSystem.BusyArmL | BlockSystem.BusyArmR);
        Report.Info($"legs busy, low blow: {legsBusy}; arms busy, high blow: {armsBusy}");
        Report.Check("blocks.fallback", legsBusy == "BlockMidL/Mid" && armsBusy == "none", $"low with the legs busy {legsBusy}, high with the arms busy {armsBusy}");
        string swordHigh = Pick(sword, AttackHeight.High, -1f, 0), swordLow = Pick(sword, AttackHeight.Low, 1f, 0);
        var swordHighDeflect = sword.PoseNode("BlockHigh")?.Deflect;
        Report.Check("blocks.sword", swordHigh == "BlockHigh/High" && swordLow == "BlockLow/Low" && swordHighDeflect == ParryDeflect.Around,
            $"high {swordHigh} ({swordHighDeflect}), low {swordLow}");

        // ------------------------------------------------------------------ the weapons' second-order springs
        {
            var sword0 = combat.Proto.TryIndex<CombatWeaponPrototype>("Sword")!;
            var hammer = combat.Proto.TryIndex<CombatWeaponPrototype>("Hammer");
            var light = WeaponSpringProfile.Of(new CombatWeaponPrototype { MassKg = 0.5f });
            var heavy = WeaponSpringProfile.Of(new CombatWeaponPrototype { MassKg = 4f });
            var swordProfile = WeaponSpringProfile.Of(sword0);
            Report.Info($"springs: dagger-ish {light.F:0.0} Hz, sword {swordProfile.F:0.0} Hz, hammer-ish {heavy.F:0.0} Hz, damping {swordProfile.Zeta:0.0}");
            // The same kick into both.
            var kick = new Vector3(6f, 0f, 0f);
            float tLight = WeaponOffsetMath.TimeToLine(Tuned(light), kick), tHeavy = WeaponOffsetMath.TimeToLine(Tuned(heavy), kick);
            Report.Check("spring.heavy-slower", heavy.F < swordProfile.F && swordProfile.F < light.F && tHeavy > tLight,
                $"same kick: back on line in {tLight:0.00} s (light) vs {tHeavy:0.00} s (heavy)");
            // The attacker's own swing: a negative response makes the tip trail its pose by about r·ζ/(2πf) times its speed, and the
            // spring takes it home once the swing is over.
            var trailing = Tuned(new WeaponSpringProfile(swordProfile.F, swordProfile.Zeta, -0.4f));
            Vector3 swing = new(10f, 0f, 0f);
            for (int i = 0; i < 24; i++) trailing.Step(1f / 60f, swing);
            float trail = trailing.Value.X;
            float expectedTrail = -0.4f * swordProfile.Zeta / (2f * MathF.PI * swordProfile.F) * swing.X;
            for (int i = 0; i < 240; i++) trailing.Step(1f / 60f, Vector3.Zero);
            Report.Check("spring.attacker-trail", trail < -0.03f && MathF.Abs(trail) < MathF.Abs(expectedTrail) * 1.6f && trailing.Value.Length() < 0.01f,
                $"a 10 m/s swing trails its pose by {-trail:0.000} m (steady state {-expectedTrail:0.000}), home again after: {trailing.Value.Length():0.000} m");
            // Peak displacement of the kick, found by stepping, against the analytic one.
            var probe = Tuned(swordProfile); probe.Kick(kick);
            float peak = 0f;
            for (int i = 0; i < 240; i++) { probe.Step(1f / 60f, Vector3.Zero); peak = MathF.Max(peak, probe.Value.Length()); }
            float predicted = kick.Length() * swordProfile.PeakPerSpeed;
            Report.Check("spring.peak", MathF.Abs(peak - predicted) < 0.15f * predicted + 0.005f, $"stepped peak {peak:0.000} m, predicted {predicted:0.000} m");
            // Stable whatever the frame time: a big kick at 50 ms, 200 ms and 1 s steps still settles and stays finite.
            bool stable = true;
            foreach (float dtStep in new[] { 0.05f, 0.2f, 1f })
            {
                var o = Tuned(swordProfile); o.Kick(new Vector3(40f, -30f, 20f));
                for (int i = 0; i < 400; i++) { o.Step(dtStep, Vector3.Zero); if (!float.IsFinite(o.Value.X + o.Value.Y + o.Value.Z) || o.Value.Length() > 50f) stable = false; }
                stable &= o.Value.Length() < 0.01f;
            }
            Report.Check("spring.stable", stable, "a 40 m/s kick settles at 50 ms, 200 ms and 1 s steps");
            var rest = Tuned(new WeaponSpringProfile(swordProfile.F, swordProfile.Zeta, 0f));
            for (int i = 0; i < 60; i++) rest.Step(1f / 60f, new Vector3(3f, 0f, 0f));
            Report.Check("spring.rest", rest.Value == Vector3.Zero && rest.OnLine, "an untouched weapon with a response of 0 stays exactly on its pose");
            var dip = WeaponSpringProfile.Of(new CombatWeaponPrototype { MassKg = 1.5f, SpringResponse = -0.3f });
            var dipping = Tuned(dip);
            for (int i = 0; i < 20; i++) dipping.Step(1f / 60f, new Vector3(5f, 0f, 0f));
            Report.Check("spring.anticipation", dipping.Value.X < -0.001f, $"response -0.3 dips against the pose's motion ({dipping.Value.X:0.0000} m)");
        }

        // ------------------------------------------------------------------ the parry's maths
        {
            float early = ParryMath.Timing(1f, 0f, 0.1f), meeting = ParryMath.Timing(0.5f, 3f, 0.1f), late = ParryMath.Timing(0.05f, 3f, 0.1f);
            Report.Check("parry.timing", late == 0f && early < meeting && early == ParryMath.EarlyQuality && meeting >= ParryMath.ParryThreshold, $"late {late:0.00}, early {early:0.00}, meeting it {meeting:0.00}");
            var s = WeaponSpringProfile.Of(combat.Proto.TryIndex<CombatWeaponPrototype>("Sword")!);
            var good = ParryMath.Exchange(1.5f, 3.5f, 12f, 1f, Vector3.UnitX, s, s);
            var soft = ParryMath.Exchange(1.5f, 3.5f, 12f, 0.35f, Vector3.UnitX, s, s);
            var huge = ParryMath.Exchange(40f, 3.5f, 60f, 1f, Vector3.UnitX, s, s);
            Report.Info($"exchange: parry kick {good.AttackerKick.Length():0.0} m/s (peak {good.Peak:0.00} m), soft {soft.AttackerKick.Length():0.0} m/s, through {soft.Through:0.00}; absurd blow peak {huge.Peak:0.00} m");
            Report.Check("parry.exchange", good.Parried && !soft.Parried && good.Through == 0f && soft.Through > 0.5f && good.AttackerKick.Length() > soft.AttackerKick.Length()
                && good.AttackerKick.Length() > good.DefenderKick.Length() && Vector3.Dot(good.AttackerKick, good.DefenderKick) < 0f,
                $"parry {good.Parried}, soft {!soft.Parried}, through {good.Through:0.00}/{soft.Through:0.00}");
            Report.Check("parry.subtle", good.Peak <= 0.4f + 1e-4f && huge.Peak <= 0.4f + 1e-4f && good.Peak > 0.05f, $"peak {good.Peak:0.00} m, never past {huge.Peak:0.00} m however hard the blow");
            var up = ParryMath.KickDirection(ParryDeflect.Up, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY);
            var asideKick = ParryMath.KickDirection(ParryDeflect.Aside, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY);
            var down = ParryMath.KickDirection(ParryDeflect.Down, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY);
            Report.Check("parry.directions", up.Y > 0.8f && asideKick.X > 0.8f && down.Y < -0.8f && up.Z < 0f, $"up {V(up)}, aside {V(asideKick)}, down {V(down)}");
            Report.Check("parry.strength", ParryMath.StrengthFactor(1f, 1f) == 1f && ParryMath.StrengthFactor(4f, 1f) < 0.5f && ParryMath.StrengthFactor(0.5f, 1f) == 1f, "a much stronger attacker carries through");
            Report.Check("riposte.hand", RiposteSystem.RiposteHand(false, true, true) == AttackLimb.HandR && RiposteSystem.RiposteHand(false, true, false) == AttackLimb.HandL
                && RiposteSystem.RiposteHand(true, false, true) == AttackLimb.HandL, "a weapon hand ripostes with itself, a bare forearm with the other hand");
        }

        // ------------------------------------------------------------------ the server's check of reported contacts
        {
            var sw = combat.Proto.TryIndex<CombatWeaponPrototype>("Sword")!;
            ParryContactMessage Report0(uint att = 1, uint def = 2, float quality = 0.9f, float impulse = -1f, float speed = 10f)
            {
                float meff = 1.5f * 3.5f / 5f;
                return new ParryContactMessage
                {
                    AttackerNetId = att,
                    DefenderNetId = def,
                    AttackerWeapon = "Sword",
                    DefenderWeapon = "Sword",
                    AttackerZone = (byte)ZoneKind.Edge,
                    DefenderZone = (byte)ZoneKind.Edge,
                    Parried = quality >= ParryMath.ParryThreshold,
                    Quality = quality,
                    ClosingSpeed = speed,
                    AttackerMass = 1.5f,
                    DefenderMass = 3.5f,
                    Peak = 0.2f,
                    Impulse = impulse >= 0f ? impulse : (1f + ParryMath.DefaultRestitution) * meff * speed * quality,
                };
            }
            var ledger = new ContactLedger();
            var first = ledger.Submit(1, Report0(), 0.0, sw);
            var second = ledger.Submit(2, Report0(quality: 0.85f), 0.1, sw);
            Report.Check("audit.agree", first == ContactVerdict.Pending && second == ContactVerdict.Agreed && ledger.TallyOf(1).Agreed == 1 && ledger.TallyOf(2).Agreed == 1,
                $"two clients, the same contact: {first} then {second}");
            var fake = ledger.Submit(1, Report0(impulse: 400f), 1.0, sw);
            var fast = ledger.Submit(1, Report0(speed: 90f), 1.1, sw);
            var lie = Report0(); lie.Parried = false;
            Report.Check("audit.implausible", fake == ContactVerdict.Implausible && fast == ContactVerdict.Implausible && ledger.Submit(1, lie, 1.2, sw) == ContactVerdict.Implausible
                && ledger.TallyOf(1).LastFault == ContactFault.Verdict, $"an impulse 40 times too big, a swing 9 times too fast and a verdict that doesn't follow its quality are all refused");
            var other = new ContactLedger();
            other.Submit(1, Report0(), 0.0, sw);
            var split = other.Submit(2, Report0(quality: 0.3f, speed: 10f), 0.1, sw);
            Report.Check("audit.disagree", split == ContactVerdict.Disagreed && other.TallyOf(1).Disagreed == 1 && other.TallyOf(2).Disagreed == 1, $"one says a parry, the other a soft block: {split}");
            var noisy = new ContactLedger();
            noisy.Submit(7, Report0(impulse: 400f), 0.0, sw);
            for (int i = 0; i < 8; i++) noisy.Submit(7, Report0(att: (uint)(10 + i)), 1.0 + i * 3.0, sw);
            var liar = new ContactLedger();
            for (int i = 0; i < 8; i++) liar.Submit(9, Report0(impulse: 400f), i, sw);
            Report.Check("audit.suspect", !noisy.Suspect(7) && liar.Suspect(9), $"one bad number among nine is noise ({noisy.TallyOf(7).Failed}/{noisy.TallyOf(7).Contacts}); eight of eight is marked");
            var lone = new ContactLedger();
            lone.Submit(3, Report0(att: 50), 0.0, sw);
            lone.Sweep(10.0);
            Report.Check("audit.unpaired", lone.TallyOf(3).Unpaired == 1 && lone.TallyOf(3).Failed == 0, "a report with no second client (an AI opponent) stands on the plausibility check alone");
        }

        // ------------------------------------------------------------------ zones and the clash
        {
            var sw = combat.Proto.TryIndex<CombatWeaponPrototype>("Sword")!;
            var thrust = sw.PoseNode("Guard_1SwordThrust");
            var slash = sw.PoseNode("Guard_1Sword_LStrike2");
            Report.Check("zones.defaults", WeaponZones.StrikeZone(sw, thrust) == ZoneKind.Point && WeaponZones.StrikeZone(sw, slash) == ZoneKind.Edge
                && WeaponZones.StrikeZone(fists, fists.PoseNode("Cross")) == ZoneKind.Bludgeon && WeaponZones.MaterialOf(fists, ZoneKind.Bludgeon) == ZoneMaterial.Flesh
                && WeaponZones.ParryZone(sw) == ZoneKind.Edge, "thrust: point, slash: edge, fists: flesh bludgeon, the sword parries with its edge");
            const float j = 10f;
            var edgeOnEdge = ClashMath.Resolve(ZoneKind.Edge, ZoneMaterial.Steel, 0.9f, ZoneKind.Edge, ZoneMaterial.Steel, 0.9f, j);
            var edgeOnArm = ClashMath.Resolve(ZoneKind.Edge, ZoneMaterial.Steel, 0.9f, ZoneKind.Bludgeon, ZoneMaterial.Flesh, 0f, j);
            var fistOnEdge = ClashMath.Resolve(ZoneKind.Bludgeon, ZoneMaterial.Flesh, 0f, ZoneKind.Edge, ZoneMaterial.Steel, 0.9f, j);
            var fistOnFist = ClashMath.Resolve(ZoneKind.Bludgeon, ZoneMaterial.Flesh, 0f, ZoneKind.Bludgeon, ZoneMaterial.Flesh, 0f, j);
            var hammerOnHand = ClashMath.Resolve(ZoneKind.Bludgeon, ZoneMaterial.Steel, 0f, ZoneKind.Bludgeon, ZoneMaterial.Flesh, 0f, j);
            Report.Check("clash.edge-on-edge", edgeOnEdge.AttackerWear > 0f && edgeOnEdge.DefenderWear > 0f && edgeOnEdge.AttackerCut == 0f && edgeOnEdge.DefenderCut == 0f,
                $"both blades nick (wear {edgeOnEdge.AttackerWear:0.000}/{edgeOnEdge.DefenderWear:0.000}), no flesh hurt");
            Report.Check("clash.edge-on-arm", edgeOnArm.DefenderCut > 10f && edgeOnArm.AttackerWear >= 0f && edgeOnArm.DefenderBlunt == 0f, $"a blade on a bare forearm cuts it ({edgeOnArm.DefenderCut:0.0})");
            Report.Check("clash.fist-on-edge", fistOnEdge.AttackerCut > 10f && fistOnEdge.DefenderWear < edgeOnEdge.DefenderWear, $"a fist on a blade is cut ({fistOnEdge.AttackerCut:0.0}), the blade barely marked");
            Report.Check("clash.fist-on-fist", fistOnFist.AttackerBlunt > 0f && MathF.Abs(fistOnFist.AttackerBlunt - fistOnFist.DefenderBlunt) < 1e-4f
                && fistOnFist.AttackerBlunt < j * ClashMath.BluntPerImpulse && fistOnFist.AttackerBlunt > j * ClashMath.BluntPerImpulse * (1f - ClashMath.NaturalBluntArmor) - 1e-4f,
                $"both bruise equally ({fistOnFist.AttackerBlunt:0.0}), a little under the raw impulse: natural armor");
            {
                // The Hammer's data lives on its item entity (a CombatWeapon component) and registers as the combat weapon.
                var hammer = ScenarioApp.C.PrototypeManager.TryIndex<CombatWeaponPrototype>("Hammer");
                bool onEntity = ScenarioApp.C.PrototypeManager.TryGetEntityPrototype("HammerItem")?.Components.ContainsKey("CombatWeapon") == true;
                var war = ScenarioApp.C.PrototypeManager.TryIndex<CombatWeaponPrototype>("WarHammer");
                bool shared = hammer != null && war != null && hammer.Graph == "HammerGraph" && war.Graph == "HammerGraph"
                    && hammer.PoseGraph.Count == 6 && war.PoseGraph.Count == 6 && !ReferenceEquals(hammer.PoseGraph[0], war.PoseGraph[0])
                    && war.MassKg > hammer.MassKg && war.PoseGraph[1].Pose == hammer.PoseGraph[1].Pose;
                Report.Check("weapon.entity-data", onEntity && hammer != null && hammer.TwoHanded && hammer.Kind == WeaponKind.Blunt && Math.Abs(hammer.MassKg - 5f) < 1e-3f && shared,
                    $"hammer from its entity: {(hammer == null ? "missing" : $"{hammer.Kind}, two-handed {hammer.TwoHanded}, {hammer.PoseGraph.Count} graph nodes, {hammer.MassKg} kg")}, on entity {onEntity}; war hammer {(war == null ? "missing" : $"{war.MassKg} kg")} shares the graph with its own copy of the nodes: {shared}");
            }
            Report.Check("clash.hammer-on-hand", hammerOnHand.DefenderBlunt > 5f && hammerOnHand.AttackerWear > 0f, $"a hammer on a hand: {hammerOnHand.DefenderBlunt:0.0} bludgeon damage to the hand");
        }

        // ------------------------------------------------------------------ in play: setup
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 60; i++) yield return null;
        var p = Player;
        Entity foe = Entity.Null;
        // This exercise requires a jaw-aimed cross. The arena also contains a creature whose swipe has Aim=None.
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent>(), (Entity e) =>
        {
            if (foe == Entity.Null && !e.Get<AiComponent>().DrawOnly && NaturalWeaponsComponent.UnarmedOf(e).Id == fists.ID) foe = e;
        });
        Report.Check("foe", p != Entity.Null && foe != Entity.Null);
        if (foe == Entity.Null || p == Entity.Null) yield break;
        foe.Remove<AiComponent>();
        Sys<WoundCareSystem>().Enabled = false;

        var spot = Pos(p);
        float yaw = MathF.PI / 2f;
        var ahead = Vector3.UnitX;
        float gap = 0.95f;
        var foeSpot = spot + ahead * gap;
        void Hold(Entity who, Vector3 at, float facing) => BalanceScenarios.Place(who, at, facing);
        // Into the Guard (not GuardAlt, whose pool has no windup) so a heavy press loads the cross.
        void FoeInGuard()
        {
            ref var fa = ref foe.Get<CombatActionComponent>();
            fa.GuardWeapon = "Fists";
            fa.GuardPose = fists.PoseIndex("Guard");
        }

        // ------------------------------------------------------------------ in play: a cross, parried by itself
        for (float t = 0; t < 1.5f; t += ScenarioApp.LastDelta) { Hold(p, spot, yaw); Hold(foe, foeSpot, yaw + MathF.PI); FoeInGuard(); yield return null; }
        int parriesBefore = combat.ParryCount;
        int stumblesBefore = Sys<HitReactionSystem>().HitStumbles;
        // Exercise the defended branch of the real roll. The first d20s are 2, 10, 19
        // so a move-selection draw before the opposed roll still leaves a defended strike.
        foe.Get<CombatActionComponent>().Random = new SharedRandom(1433);
        foe.Get<CombatActionComponent>().Intent.Heavy = true;
        var states = new System.Text.StringBuilder();
        var trace = new System.Text.StringBuilder();
        var last = (CombatActionState)255;
        bool staggered = false, offLine = false, counterOpen = false, pastLine = false;
        float peakOffset = 0f, offLineFor = 0f, lockout = 0f, boundFor = 0f; bool defenderHeld = false, movedApart = false; (Entity Defender, string Node, AttackHeight Want, AttackHeight Used) pickAtParry = default;
        Vector3 spotBefore = Pos(p);
        for (float t = 0; t < 4f; t += ScenarioApp.LastDelta)
        {
            Hold(p, spot, yaw); Hold(foe, foeSpot, yaw + MathF.PI);
            p.Get<CombatActionComponent>().Intent.Block = true;
            yield return null;
            var fa = foe.Get<CombatActionComponent>();
            if (fa.State != last) { states.Append($"{fa.State}@{t:0.00} "); last = fa.State; }
            staggered |= fa.State == CombatActionState.Staggered;
            if (combat.ParryCount > parriesBefore && pickAtParry.Node == null) pickAtParry = Sys<BlockSystem>().LastBlockPick;
            if (combat.ParryCount > parriesBefore)
            {
                float off = combat.WeaponOffsetOf(foe, AttackLimb.HandL).Length() + combat.WeaponOffsetOf(foe, AttackLimb.HandR).Length();
                trace.Append($"[{t:0.00}s off {off:0.000} v {combat.WeaponVelocityOf(foe, false).Length():0.0}/{combat.WeaponVelocityOf(foe, true).Length():0.0} line {combat.WeaponOnLine(foe, false)}/{combat.WeaponOnLine(foe, true)}] ");
                peakOffset = MathF.Max(peakOffset, off);
                if (!combat.WeaponOnLine(foe, true) || !combat.WeaponOnLine(foe, false)) { offLine = true; offLineFor += ScenarioApp.LastDelta; lockout = MathF.Max(lockout, fa.BlockedLockout); }
                else if (offLine) pastLine = true;
                counterOpen |= p.Get<CombatActionComponent>().CounterWindow > 0f && p.Get<CombatActionComponent>().CounterFrom == foe;
            }
            if (pastLine) break;
        }
        var lp = combat.LastParry;
        Report.Info($"cross trace: {trace}");
        Report.Info($"cross: foe states {states}; block pick {Sys<BlockSystem>().LastBlockPick.Node} (wanted {Sys<BlockSystem>().LastBlockPick.Want}); parry quality {lp.Quality:0.00}, parried {lp.Parried}, impulse {lp.Impulse:0.0}, " +
            $"tip knocked up to {peakOffset:0.00} m, back on line after {offLineFor:0.00} s (spring said {lp.Recovery:0.00} s), zones {lp.AttackerZone} on {lp.DefenderZone}");
        Report.Check("play.block-picked", pickAtParry.Defender == p && pickAtParry.Node.StartsWith("Block", StringComparison.Ordinal),
            $"{pickAtParry.Node} for a {pickAtParry.Want} blow");
        Report.Check("play.parry", combat.ParryCount > parriesBefore && lp.Attacker == foe && lp.Defender == p && lp.Impulse > 0f, $"parries {combat.ParryCount - parriesBefore}, by the player on the foe's blow {lp.Defender == p}");
        Report.Check("play.no-bind", !staggered,
            $"the foe is neither held nor staggered: {states}");
        float parryMaxPeak = ParrySystem.Config(p).ParryMaxPeak;
        Report.Check("play.knocked-off-line", offLine && peakOffset > 0.01f && peakOffset <= parryMaxPeak + 0.05f && lockout > 0f,
            $"foe's weapon knocked {peakOffset:0.00} m (never past {parryMaxPeak:0.00}), locked out while off its line {lockout > 0f}");
        Report.Check("play.recovers", pastLine && offLineFor > 0.01f && offLineFor < 2.5f, $"back on its line after {offLineFor:0.00} s, from the spring");
        Report.Check("play.riposte-window", counterOpen, $"the player's counter window opened on the foe's blow: {counterOpen}");
        Report.Check("play.no-stumble", Sys<HitReactionSystem>().HitStumbles == stumblesBefore && !p.Get<HitReactionComponent>().Stumbling && !foe.Get<HitReactionComponent>().Stumbling,
            $"fist on fist leaves both on their feet: stumbles {Sys<HitReactionSystem>().HitStumbles - stumblesBefore}");
        Report.Check("play.not-thrown", Vector3.Distance(Pos(p), spotBefore) < 0.6f, $"the defender stayed at their spot ({Vector3.Distance(Pos(p), spotBefore):0.00} m)");

        // A shuffle should move the aim. An evade on the next step should freeze that last sample.
        // The parry bruised both fists: wait for the foe to stop flinching and its weapon to be back on line before it strikes.
        Sys<DamageSystem>().Restore(foe);
        Sys<BodySystem>().Restore(foe);
        for (float t = 0; t < 1.2f || (t < 8f && (!combat.CanStrike(foe) || !combat.WeaponOnLine(foe, true) || !combat.WeaponOnLine(foe, false)
                 || foe.Get<CombatActionComponent>().State != CombatActionState.Idle)); t += ScenarioApp.LastDelta)
        { Hold(p, spot, yaw); Hold(foe, foeSpot, yaw + MathF.PI); FoeInGuard(); yield return null; }
        p.Get<CombatActionComponent>().AutoDefend = false;
        foe.Get<CombatActionComponent>().AimLocked = false;
        foe.Get<CombatActionComponent>().Intent.Heavy = true;
        Vector3D<double> initialAim = default, beforeDodge = default;
        bool trackingStarted = false, tracked = false, locked = false;
        float drift = 0f;
        int samples = 0;
        var shuffle = spot + new Vector3(0f, 0f, 0.15f);
        var aside = spot + new Vector3(0f, 0f, 0.65f);
        for (float t = 0; t < 1.5f; t += ScenarioApp.LastDelta)
        {
            Hold(foe, foeSpot, yaw + MathF.PI); FoeInGuard();
            Hold(p, tracked ? aside : trackingStarted ? shuffle : spot, yaw);
            p.Get<CombatMovementComponent>().EvadeTime = tracked && !locked ? 0.35f : 0f;
            yield return null;
            var fa = foe.Get<CombatActionComponent>();
            if (trackingStarted && fa.State is CombatActionState.Recovery or CombatActionState.Idle) break;
            if (fa.State is not (CombatActionState.Windup or CombatActionState.Active) || fa.AimBone == null) continue;
            if (!trackingStarted) { initialAim = fa.AimVital; trackingStarted = true; continue; }
            if (!tracked)
            {
                if (!fa.AimLocked && (fa.AimVital - initialAim).Length > 0.08)
                {
                    tracked = true;
                    beforeDodge = fa.AimVital;
                }
                continue;
            }
            if (locked) samples++;
            locked = fa.AimLocked && fa.AimLockPoint == beforeDodge;
            drift = MathF.Max(drift, (float)(fa.AimVital - beforeDodge).Length);
        }
        p.Get<CombatMovementComponent>().EvadeTime = 0f;
        Report.Check("lock.world", tracked && locked && samples > 0 && drift < 1e-3f,
            $"tracked shuffle {tracked}, locked on evade {locked}, drift {drift:0.000} m over {samples} frames after evade");
        p.Get<CombatActionComponent>().AutoDefend = true;

        // ------------------------------------------------------------------ blades: a slash parried by the guarding sword
        void Arm(Entity e)
        {
            var weapons = new WeaponView(e);
            if (weapons.ItemAt(weapons.IndexOf("Sword")) is { } swordItem)
                Sys<WeaponGripSystem>().Swap(e, weapons.Held, swordItem);
            else Sys<WeaponGripSystem>().Give(e, "Sword");
        }
        Arm(p); Arm(foe);
        var swordGap = spot + ahead * 2.0f;  // moved back once to break the bind
        for (float t = 0; t < 2.5f; t += ScenarioApp.LastDelta)
        {
            Hold(p, spot, yaw); Hold(foe, swordGap, yaw + MathF.PI);
            p.Get<CombatActionComponent>().Intent.Block = true;
            yield return null;
        }
        {
            var ph = p.Get<HitReactionComponent>();
            Report.Info($"before the sword: player state {p.Get<CombatActionComponent>().State}, knocked down {ph.KnockedDown}, stumbling {ph.Stumbling}; foe state {foe.Get<CombatActionComponent>().State}");
            // An armed fighter blocking holds the sword graph's own guard (it used to move only the grip hand).
            var pa = p.Get<CombatActionComponent>();
            float armedGuard = Sys<GuardAnimationSystem>().GuardWeight(p);
            Report.Check("blade.guard-pose", pa.GuardPoseId is { Length: > 0 } && armedGuard > 0.9f, $"blocking {pa.Blocking}, guard {pa.GuardPoseId ?? "none"}, weight {armedGuard:0.00}");
        }
        int bladeBefore = combat.ParryCount;
        int hitsBefore = Sys<DamageSystem>().RecentHits.Count;
        bool bladeOff = false, bladeApart = false;
        float bladePeak = 0f;
        var bladeStates = new System.Text.StringBuilder();
        var bladeTrace = new System.Text.StringBuilder();
        var bladeLast = (CombatActionState)255;
        // A heavy blow: the windup is what the defender reads, so the guard goes in to meet the blade.
        foe.Get<CombatActionComponent>().Intent.Heavy = true;
        for (float t = 0; t < 3f; t += ScenarioApp.LastDelta)
        {
            Hold(p, spot, yaw); Hold(foe, swordGap, yaw + MathF.PI);
            p.Get<CombatActionComponent>().Intent.Block = true;
            yield return null;
            var fs = foe.Get<CombatActionComponent>();
            if (fs.State != bladeLast) { bladeStates.Append($"{fs.State}@{t:0.00} "); bladeLast = fs.State; }
            if (bladeTrace.Length < 1200) bladeTrace.Append($"{t:0.00}:{p.Get<CombatActionComponent>().DefendWeight:0.0}/{fs.StateTime:0.00}/{combat.ParryCount - bladeBefore} ");
            if (combat.ParryCount > bladeBefore)
            {
                bladePeak = MathF.Max(bladePeak, combat.WeaponOffsetOf(foe, AttackLimb.HandR).Length());
                bladeOff |= !combat.WeaponOnLine(foe, false);
            }
        }
        var bp = combat.LastParry;
        Report.Info($"sword guard: limb {combat.LastBlockLimb}, pick {Sys<BlockSystem>().LastBlockPick.Node}, defend side {p.Get<CombatActionComponent>().DefendSide}, defend point {p.Get<CombatActionComponent>().DefendPoint}, blade {p.Get<CombatActionComponent>().DefendBlade}, guard weapon {combat.GuardBladeLength(p):0.00} m; foe at {Pos(foe)} player at {Pos(p)}");
        Report.Info($"sword trace (t:defendWeight/foeStateTime/parries): {bladeTrace}");
        Report.Info($"sword: foe-player gap {Vector3.Distance(Pos(foe), Pos(p)):0.00} m, hits recorded {Sys<DamageSystem>().RecentHits.Count - hitsBefore}, last hit {Sys<DamageSystem>().RecentHits.LastOrDefault().Hit.Bone ?? "none"} ({Sys<DamageSystem>().RecentHits.LastOrDefault().Defense}), sweeps {combat.LastSweeps.Count}; foe states {bladeStates}; player defense {p.Get<CombatActionComponent>().Defense}, last defense rail {Sys<DamageSystem>().LastDefense.Rail ?? "none"}; foe weapon {combat.CurrentWeapon(foe)?.ID ?? "none"}, parries {combat.ParryCount - bladeBefore}, quality {bp.Quality:0.00}, zones {bp.AttackerZone} on {bp.DefenderZone}, knocked {bladePeak:0.00} m, wear {string.Join(", ", combat.WearTally.Select(kv => $"{kv.Key} {kv.Value:0.000}"))}");
        Report.Check("blade.parry", combat.ParryCount > bladeBefore && bp.Attacker == foe && bp.AttackerZone == ZoneKind.Edge && bp.DefenderZone == ZoneKind.Edge && bp.Parried && bladeOff,
            $"parries {combat.ParryCount - bladeBefore}, edge on edge, parried {bp.Parried}, the foe's blade knocked off its line {bladeOff}");
        {
            var hs = Sys<BladeGeometrySystem>().HitShapesOf(foe);
            var definition = combat.Proto.TryIndex<WeaponDefinitionPrototype>("Sword")!;
            bool matches = hs.Count == definition.HitShapes.Count && definition.HitShapes.All(shape =>
                hs.Any(h => h.Name == shape.Name && h.Damage == shape.Damage && h.Radius == shape.Radius
                    && (h.A == h.B) == shape.IsPoint));
            Report.Check("shapes.world", matches && hs.Any(h => h.Damage == DamageType.Blade && (h.A - h.B).Length > 0.5f)
                && hs.Any(h => h.A == h.B), $"drawn sword shapes {hs.Count}, authored {definition.HitShapes.Count}, match {matches}");
        }
        Report.Check("blade.wear", combat.WearTally.TryGetValue("Sword", out float wear) && wear > 0f, $"the clash worked out wear for the swords ({wear:0.000}); items stay indestructible");

        swordGap = spot + ahead * 2.0f;

        // ------------------------------------------------------------------ world interaction: a weapon on the floor is taken within reach
        // The wielded weapon fills a hand: put it away first so the hands are free.
        wield.RequestStow(p);
        for (float t = 0; t < 1.5f; t += ScenarioApp.LastDelta) { Hold(p, spot, yaw); Hold(foe, swordGap, yaw + MathF.PI); yield return null; }
        {
            var at = combat.Proto.SpawnFromPrototype("WarHammerItem");
            var far = combat.Proto.SpawnFromPrototype("WarHammerItem");
            at.Add(new FloorItemComponent()); far.Add(new FloorItemComponent());
            var here = p.Get<TransformComponent>().Position;
            at.Get<TransformComponent>().Position = here + new Silk.NET.Maths.Vector3D<double>(0.5, 0, 0);
            far.Get<TransformComponent>().Position = here + new Silk.NET.Maths.Vector3D<double>(8, 0, 0);
            bool seen = wield.NearestFloorWeapon(p, 3.0, out var nearest, out _) && nearest == at;
            bool farTaken = wield.TryPickUp(p, far);
            int carriedBefore = wield.CarriedWeapons(p).Count;
            bool taken = wield.TryPickUp(p, at);
            taken &= at.Has<FloorItemComponent>();
            while (HandReachSystem.Busy(p)) { Hold(p, spot, yaw); Hold(foe, swordGap, yaw + MathF.PI); yield return null; }
            bool carried = wield.CarriedWeapons(p).Count == carriedBefore + 1 && wield.CarriedWeapons(p).Exists(c => c.Id == "WarHammer");
            Report.Check("world.pickup", seen && !farTaken && taken && carried && !at.Has<FloorItemComponent>() && far.Has<FloorItemComponent>(),
                $"seen {seen}, far one refused {!farTaken}, near one taken {taken}, carried {carried}, free {hands.FreeHands(p)}, held {wield.WieldedId(p)}");
            // Hands: the two-handed hammer fills both, so a knife on the floor cannot be taken until it is let go.
            var knife = combat.Proto.SpawnFromPrototype("KnifeItem");
            var plank = combat.Proto.SpawnFromPrototype("SwordItem");
            knife.Add(new FloorItemComponent()); plank.Add(new FloorItemComponent());
            knife.Get<TransformComponent>().Position = here + new Silk.NET.Maths.Vector3D<double>(0.4, 0, 0);
            plank.Get<TransformComponent>().Position = here + new Silk.NET.Maths.Vector3D<double>(0.4, 0, 0.2);
            bool bothHeld = hands.FreeHands(p) == 0 && hands.HeldIn(p, true) == at && hands.HeldIn(p, false) == at;
            bool full = !wield.TryPickUp(p, knife);
            hands.LetGo(p, at);
            bool grabbed = wield.TryPickUp(p, knife);
            while (HandReachSystem.Busy(p)) { Hold(p, spot, yaw); Hold(foe, swordGap, yaw + MathF.PI); yield return null; }
            grabbed &= !wield.TryPickUp(p, plank) && hands.SwitchHand(p) && wield.TryPickUp(p, plank);
            while (HandReachSystem.Busy(p)) { Hold(p, spot, yaw); Hold(foe, swordGap, yaw + MathF.PI); yield return null; }
            grabbed &= hands.FreeHands(p) == 0;
            bool plain = WeaponGripSystem.IsImprovised(ScenarioApp.C.World.Create(new TransformComponent()));
            Report.Check("hands.hold", bothHeld && full && grabbed && plain && !WeaponGripSystem.IsImprovised(knife),
                $"two-handed fills both {bothHeld}, hands full refuses {full}, let go then two one-handers {grabbed}, a bare item is improvised {plain}");
            if (SkeletonHierarchy.IsAlive(far)) ScenarioApp.C.World.Destroy(far);
        }

        {
            var reach = Sys<HandReachSystem>();
            var hierarchy = Sys<Asswipe.Client.Systems.EntityHierarchySystem>();
            var world = ScenarioApp.C.World;
            var owner = world.Create(new TransformComponent(), new HandsComponent(), new ActiveHandComponent());
            var hand = world.Create(new TransformComponent(), new HandComponent());
            var item = world.Create(new TransformComponent(), new ItemComponent());
            hierarchy.AttachChild(owner, hand);
            bool started = reach.Grab(owner, item);
            item.Get<TransformComponent>().Position = new(9, 0, 0);
            yield return null;
            bool cancelled = !HandReachSystem.Busy(owner) && hands.FreeHands(owner) == 1;
            item.Get<TransformComponent>().Position = new(0.3, 0, 0);
            hierarchy.AttachChild(owner, item);
            bool attached = !reach.Grab(owner, item);
            hierarchy.DetachChild(owner, item);
            var picker = Sys<AltClickSystem>();
            var overlay = Sys<DebugOverlaySystem>();
            var previous = overlay.Layers;
            overlay.Layers = DebugOverlayLayers.Click;
            yield return null;
            yield return null;
            bool visible = overlay.ClickPanelVisible && picker.Inspect;
            overlay.Layers = DebugOverlayLayers.None;
            yield return null;
            bool cleared = !overlay.ClickPanelVisible && !picker.Inspect;
            overlay.Layers = previous;
            var origin = new Vector3D<double>(0.3, 2, 0);
            var hover = picker.Resolve(owner, origin, -Vector3.UnitY, false);
            bool preview = hover.Contains($"Item #{item.Id}") && !HandReachSystem.Busy(owner)
                && picker.Marker is { } hit && hit.X == 0.3;
            var result = picker.Resolve(owner, origin, -Vector3.UnitY, true);
            bool retry = HandReachSystem.Busy(owner);
            Report.Check("hands.click", visible && cleared && preview && retry && result.Contains("pickup started"),
                $"visible {visible}, cleared {cleared}, preview {preview}, click {result}");
            for (int i = 0; i < 180 && HandReachSystem.Busy(owner); i++) yield return null;
            hierarchy.DetachChild(owner, hand);
            bool retained = HandsSystem.All(owner).Length == 0 && HandsSystem.Held(hand) == item &&
                SkeletonHierarchy.TryGetParent(item, out var parent) && parent == hand;
            hierarchy.AttachChild(owner, hand);
            bool drop = reach.DropHeld(owner, new(0.6, 0, 0));
            bool fell = false;
            for (int i = 0; i < 180 && (HandReachSystem.Busy(owner) || item.Has<FloorItemComponent>() && item.Get<FloorItemComponent>().Falling); i++)
            {
                yield return null;
                fell |= item.Has<FloorItemComponent>() && item.Get<FloorItemComponent>().Falling;
            }
            var end = item.Get<TransformComponent>().Position;
            Report.Check("hands.loose", started && cancelled && attached && retry && retained && drop && fell &&
                hands.FreeHands(owner) == 1 && end.Y == 0 && end.X == 0.6 && !item.Has<ParentComponent>(),
                $"start {started}, cancelled {cancelled}, attached refused {attached}, retry {retry}, retained {retained}, drop {drop}, fell {fell}, end {end}");
            world.Destroy(item);
            world.Destroy(hand);
            world.Destroy(owner);
        }

        // ------------------------------------------------------------------ no knockdown: a floor-level blow is a hard stumble
        Sys<DamageSystem>().Restore(p);
        Sys<BodySystem>().Restore(p);
        for (float t = 0; t < 2f; t += ScenarioApp.LastDelta) { Hold(p, spot, yaw); Hold(foe, swordGap, yaw + MathF.PI); yield return null; }
        // Let any stumble left over from the contest play out first: the check is about this blow.
        for (float t = 0; t < 4f && p.Get<HitReactionComponent>().Stumbling; t += ScenarioApp.LastDelta) { Hold(p, spot, yaw); Hold(foe, swordGap, yaw + MathF.PI); yield return null; }
        var reactions = Sys<HitReactionSystem>();
        int stumblesBeforeHard = Sys<StumbleSystem>().Stumbles;
        var pushDir = new Vector3(0f, 0f, 1f);
        reactions.React(new CharacterHitEvent(p, "chest", Pos(p).ToDouble() + new Silk.NET.Maths.Vector3D<double>(0, 1.2, 0), pushDir, 200f, 5f, HitFlags.Knockdown | HitFlags.Launch));
        Report.Check("hit.hard-stumble", Sys<StumbleSystem>().Stumbles > stumblesBeforeHard && p.Get<HitReactionComponent>().Stumbling,
            $"a launch-level blow is a stumble, not a drop: stumbles +{Sys<StumbleSystem>().Stumbles - stumblesBeforeHard}, stumbling {p.Get<HitReactionComponent>().Stumbling} ({Sys<StumbleSystem>().LastStumbleRefusal})");
    }
}
