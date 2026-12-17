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
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Binds and blocks in the Arena. First the pure parts: the block poses in the fists' and the sword's graphs, which one
/// the defence picks for a blow's height and side (and what it falls back to when limbs are busy), and the bind's socket
/// and push-off geometry. Then in play: the foe throws a cross at the player, who blocks it; the blow binds on the
/// forearm's socket, facing out along its surface, the fist is held there and the block pushes it off. The foe's strike
/// locks the spot it goes for in the world (moving the player off it doesn't drag the strike after it). Last, both with
/// swords: a slash bound on the guarding blade. Every check prints a RESULT line (see <see cref="BindTests"/>).
/// </summary>
public static class BindScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static Entity Player => Sys<SinglePlayerSystem>().PlayerEntity;
    static Vector3 Pos(Entity e) => e.Get<TransformComponent>().Position.ToFloat();
    static string V(Vector3 v) => $"({v.X:0.00}, {v.Y:0.00}, {v.Z:0.00})";

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var combat = Sys<CombatActionSystem>();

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
            int i = combat.SelectBlock(w, want, side, busy, ref random, out var used);
            return i < 0 ? "none" : $"{w.PoseGraph[i].Name}/{used}";
        }
        string highL = Pick(fists, AttackHeight.High, 1f, 0), midR = Pick(fists, AttackHeight.Mid, -1f, 0), lowL = Pick(fists, AttackHeight.Low, 1f, 0);
        Report.Info($"fists: high on the left {highL}, mid on the right {midR}, low on the left {lowL}");
        Report.Check("blocks.by-height", highL == "BlockHighL/High" && midR == "BlockMidR/Mid" && lowL == "BlockLowL/Low", $"{highL}, {midR}, {lowL}");
        string busyArm = Pick(fists, AttackHeight.High, 1f, CombatActionSystem.BusyArmL);
        Report.Check("blocks.busy-side", busyArm == "BlockHighR/High", $"left arm busy, a high blow on the left: {busyArm}");
        string legsBusy = Pick(fists, AttackHeight.Low, 1f, CombatActionSystem.BusyLegL | CombatActionSystem.BusyLegR);
        string armsBusy = Pick(fists, AttackHeight.High, 1f, CombatActionSystem.BusyArmL | CombatActionSystem.BusyArmR);
        Report.Info($"legs busy, low blow: {legsBusy}; arms busy, high blow: {armsBusy}");
        Report.Check("blocks.fallback", legsBusy == "BlockMidL/Mid" && armsBusy == "none", $"low with the legs busy {legsBusy}, high with the arms busy {armsBusy}");
        string swordHigh = Pick(sword, AttackHeight.High, -1f, 0), swordLow = Pick(sword, AttackHeight.Low, 1f, 0);
        var swordHighDeflect = sword.PoseNode("BlockHigh")?.Deflect;
        Report.Check("blocks.sword", swordHigh == "BlockHigh/High" && swordLow == "BlockLow/Low" && swordHighDeflect == BindDeflect.Around,
            $"high {swordHigh} ({swordHighDeflect}), low {swordLow}");

        // ------------------------------------------------------------------ socket and push-off geometry
        {
            // A rail along +Y; a blow coming in along -Z from in front, its tip a little in front of the rail.
            BindMath.Socket(new Vector3(0, 1, 0), new Vector3(0, 1.3f, 0), new Vector3(0.01f, 1.1f, 0.05f), -Vector3.UnitZ, out var point, out var normal, out float t);
            bool onRail = MathF.Abs(point.Y - 1.1f) < 1e-3f && MathF.Abs(point.X) < 1e-4f && MathF.Abs(t - 1f / 3f) < 1e-3f;
            bool normalOk = MathF.Abs(normal.Length() - 1f) < 1e-3f && MathF.Abs(normal.Y) < 1e-3f && normal.Z > 0.9f;
            // A tip that went through the rail still binds on the face toward the attacker.
            BindMath.Socket(new Vector3(0, 1, 0), new Vector3(0, 1.3f, 0), new Vector3(0f, 1.1f, -0.04f), -Vector3.UnitZ, out _, out var through, out _);
            Report.Check("socket.normal", onRail && normalOk && through.Z > 0.9f, $"socket {V(point)} t {t:0.000}, normal {V(normal)}, through the rail {V(through)}");
            Vector3 hold = new(0f, 1.2f, 0.3f), side = Vector3.UnitX, up = Vector3.UnitY, pivot = new(0f, 1.2f, 0.6f);
            var sideways = BindMath.Deflect(BindDeflect.Aside, hold, side, up, pivot, 0.3f, 0.9f, 1f) - hold;
            var lift = BindMath.Deflect(BindDeflect.Up, hold, side, up, pivot, 0.3f, 0.9f, 1f) - hold;
            var press = BindMath.Deflect(BindDeflect.Down, hold, side, up, pivot, 0.3f, 0.9f, 1f) - hold;
            var round = BindMath.Deflect(BindDeflect.Around, hold, side, up, pivot, 0.3f, 0.9f, 1f);
            var snap = BindMath.Deflect(BindDeflect.Up, hold, side, up, pivot, 0.3f, 0.9f, BindMath.SnapShare * 0.9f);
            float r0 = Vector2.Distance(new Vector2(hold.X, hold.Z), new Vector2(pivot.X, pivot.Z));
            float r1 = Vector2.Distance(new Vector2(round.X, round.Z), new Vector2(pivot.X, pivot.Z));
            Report.Info($"push-off: aside {V(sideways)}, up {V(lift)}, down {V(press)}, around to {V(round)} (radius {r0:0.000} -> {r1:0.000}), during the snap {V(snap - hold)}");
            Report.Check("deflect.directions",
                sideways.X > 0.29f && lift.Y > 0.29f && press.Y < -0.29f && MathF.Abs(r1 - r0) < 1e-3f && round.X > 0.1f && (snap - hold).Length() < 1e-4f,
                $"aside {V(sideways)}, up {V(lift)}, down {V(press)}, around {V(round)}");
        }

        // ------------------------------------------------------------------ in play: a cross blocked and bound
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
        for (float t = 0; t < 1.5f; t += ScenarioApp.LastDelta) { Hold(p, spot, yaw); Hold(foe, foeSpot, yaw + MathF.PI); FoeInGuard(); yield return null; }

        // Every blow that meets the guard binds (the strength band wide open), so the bind always happens.
        float band = combat.BlockStopBand;
        combat.BlockStopBand = 10f;
        int bindsBefore = combat.BindCount;
        var bones = new Dictionary<string, Entity>(StringComparer.Ordinal);
        SkeletonHierarchy.BuildBoneNameMap(foe, bones);
        foe.Get<CombatActionComponent>().Intent.Heavy = true;
        bool bound = false;
        float handToSocket = float.MaxValue, defendMoved = 0f;
        Vector3 defendStart = default;
        var states = new System.Text.StringBuilder();
        var last = (CombatActionState)255;
        for (float t = 0; t < 2.5f; t += ScenarioApp.LastDelta)
        {
            Hold(p, spot, yaw); Hold(foe, foeSpot, yaw + MathF.PI);
            p.Get<CombatActionComponent>().Intent.Block = true;
            yield return null;
            var fa = foe.Get<CombatActionComponent>();
            if (fa.State != last) { states.Append($"{fa.State}@{t:0.00} "); last = fa.State; }
            if (fa.State == CombatActionState.Bound && fa.BindAttacker)
            {
                if (!bound) defendStart = p.Get<CombatActionComponent>().DefendPoint;
                bound = true;
                defendMoved = MathF.Max(defendMoved, Vector3.Distance(p.Get<CombatActionComponent>().DefendPoint, defendStart));
                if (combat.TryBindPoint(foe, out var target) && bones.TryGetValue("hand.R", out var hand))
                    handToSocket = MathF.Min(handToSocket, Vector3.Distance(SkeletonHierarchy.ComputeWorldMatrix(hand).GetTranslation().ToFloat(), target.ToFloat()));
            }
            else if (bound && fa.State != CombatActionState.Bound) break;
        }
        Report.Info($"cross: foe states {states}; block pick {combat.LastBlockPick.Node} (wanted {combat.LastBlockPick.Want}, from {combat.LastBlockPick.Used}), clash {combat.LastClash.Outcome}");
        var bind = combat.LastBind;
        bool ours = combat.BindCount > bindsBefore && bind.Attacker == foe && bind.Defender == p;
        Report.Check("play.block-picked", combat.LastBlockPick.Defender == p && combat.LastBlockPick.Node.StartsWith("Block", StringComparison.Ordinal),
            $"{combat.LastBlockPick.Node} for a {combat.LastBlockPick.Want} blow");
        Report.Check("play.bind", ours && bound && !bind.Blade, $"binds {combat.BindCount - bindsBefore}, last by the foe on the player {ours}, foe bound {bound}, blade {bind.Blade}");
        if (ours)
        {
            Vector3 toFoe = Pos(foe) - bind.Socket;
            float standoff = Vector3.Distance(bind.Held, bind.Socket + bind.Normal * combat.LimbBindStandoff);
            Report.Info($"socket {V(bind.Socket)}, normal {V(bind.Normal)}, held at {V(bind.Held)} ({standoff:0.0000} m off socket + normal x standoff), deflect {bind.Deflect}");
            Report.Check("play.socket-faces-out", MathF.Abs(bind.Normal.Length() - 1f) < 0.01f && Vector3.Dot(bind.Normal, toFoe) > 0f && standoff < 1e-3f,
                $"normal {V(bind.Normal)}, toward the foe {Vector3.Dot(bind.Normal, Vector3.Normalize(toFoe)):0.00}, held {standoff:0.0000} m off the socket");
            Report.Check("play.hand-on-socket", handToSocket < 0.12f, $"striking hand came within {handToSocket:0.000} m of the bind point");
            var end = combat.LastDeflectEnd;
            var push = end.To - end.From;
            var node = fists.PoseNode(combat.LastBlockPick.Node);
            Vector3 up = Vector3.UnitY;
            bool dirOk = bind.Deflect switch
            {
                BindDeflect.Up => Vector3.Dot(push, up) > 0.15f,
                BindDeflect.Down => Vector3.Dot(push, up) < -0.15f,
                _ => push.Length() > 0.15f,
            };
            Report.Info($"pushed off {bind.Deflect} by {V(push)} ({push.Length():0.00} m); the blocking limb's meeting point moved {defendMoved:0.00} m");
            Report.Check("play.deflect", end.Attacker == foe && node != null && bind.Deflect == node.Deflect && dirOk,
                $"block {node?.Name} says {node?.Deflect}, bind pushed {bind.Deflect} by {V(push)}");
            Report.Check("play.block-follows", defendMoved > 0.15f, $"blocking limb's meeting point moved {defendMoved:0.00} m with the push-off");
        }
        combat.BlockStopBand = band;

        // ------------------------------------------------------------------ strike lock
        // A cross thrown, and the player stepped half a metre aside during the windup: the strike keeps going for where the
        // jaw was when it started.
        for (float t = 0; t < 1.2f; t += ScenarioApp.LastDelta) { Hold(p, spot, yaw); Hold(foe, foeSpot, yaw + MathF.PI); FoeInGuard(); yield return null; }
        p.Get<CombatActionComponent>().AutoDefend = false;
        foe.Get<CombatActionComponent>().Intent.Heavy = true;
        Vector3D<double> locked = default;
        bool gotLock = false, stepped = false, held = true;
        float drift = 0f;
        int samples = 0;
        var aside = spot + new Vector3(0f, 0f, 0.5f);
        for (float t = 0; t < 1.5f; t += ScenarioApp.LastDelta)
        {
            Hold(foe, foeSpot, yaw + MathF.PI);
            Hold(p, stepped ? aside : spot, yaw);
            yield return null;
            var fa = foe.Get<CombatActionComponent>();
            if (!gotLock && fa.AimLocked && combat.LastLock.Attacker == foe) { locked = combat.LastLock.Point; gotLock = true; stepped = true; continue; }
            if (gotLock && fa.State == CombatActionState.Windup && combat.LastAim.Attacker == foe)
            {
                drift = MathF.Max(drift, (float)(combat.LastAim.Point - locked).Length);
                samples++;
                held &= fa.AimLockPoint == locked;
            }
            if (gotLock && fa.State is CombatActionState.Recovery or CombatActionState.Idle) break;
        }
        bool jawMoved = combat.TryVitalPoint(p, "Jaw", fists.PoseNode("Cross")!, out var jawNow) && (jawNow - locked).Length > 0.3;
        Report.Info($"lock: locked {gotLock} at {V(locked.ToFloat())}, aim drifted {drift:0.000} m off it over {samples} windup frames, jaw now {(jawNow - locked).Length:0.00} m away");
        Report.Check("lock.world", gotLock && held && samples > 0 && drift < 1e-3f && jawMoved, $"locked {gotLock}, held {held}, aim drift {drift:0.000} m over {samples} frames, jaw moved off it {jawMoved}");
        p.Get<CombatActionComponent>().AutoDefend = true;

        // ------------------------------------------------------------------ blades: a slash bound on the guarding sword
        static void Arm(Entity e)
        {
            ref var l = ref e.Get<LoadoutComponent>();
            l.Slots = new List<ProtoId<CombatWeaponPrototype>> { "Sword" };
            l.Counts = new[] { 1 };
            l.Thrown = new[] { false };
            l.Start = 0;
            l.Current = 0;
            l.Initialized = true;
        }
        Arm(p); Arm(foe);
        var swordGap = spot + ahead * 1.25f;
        for (float t = 0; t < 2.5f; t += ScenarioApp.LastDelta)
        {
            Hold(p, spot, yaw); Hold(foe, swordGap, yaw + MathF.PI);
            p.Get<CombatActionComponent>().Intent.Block = true;
            yield return null;
        }
        {
            // An armed fighter blocking holds the sword graph's own guard (it used to move only the grip hand).
            var pa = p.Get<CombatActionComponent>();
            float armedGuard = Sys<Asswipe.Client.Systems.Animation.ManeuverAnimationSystem>().GuardWeight(p);
            Report.Check("blade.guard-pose", pa.GuardPoseId is { Length: > 0 } && armedGuard > 0.9f, $"blocking {pa.Blocking}, guard {pa.GuardPoseId ?? "none"}, weight {armedGuard:0.00}");
        }
        int bladeBefore = combat.BindCount;
        bool bladeBound = false;
        foe.Get<CombatActionComponent>().Intent.Attack = true;
        for (float t = 0; t < 2f; t += ScenarioApp.LastDelta)
        {
            Hold(p, spot, yaw); Hold(foe, swordGap, yaw + MathF.PI);
            p.Get<CombatActionComponent>().Intent.Block = true;
            yield return null;
            var fa = foe.Get<CombatActionComponent>();
            bladeBound |= fa.State == CombatActionState.Bound && fa.BindAttacker;
            if (bladeBound && fa.State != CombatActionState.Bound) break;
        }
        var bb = combat.LastBind;
        bool bladeOurs = combat.BindCount > bladeBefore && bb.Attacker == foe && bb.Blade;
        Report.Info($"sword: foe weapon {combat.CurrentWeapon(foe)?.ID ?? "none"}, rails on the player {Sys<DamageSystem>().DefenderOf(p, out _, Pos(p)).Rails?.Count ?? 0}, last defense {Sys<DamageSystem>().LastDefense.Rail ?? "none"}, bound {bladeBound}, socket {V(bb.Socket)} normal {V(bb.Normal)} deflect {bb.Deflect}");
        Report.Check("blade.bind", bladeOurs && bladeBound && Vector3.Dot(bb.Normal, Pos(foe) - bb.Socket) > 0f,
            $"blade binds {combat.BindCount - bladeBefore}, foe bound {bladeBound}, normal toward the foe {Vector3.Dot(bb.Normal, Pos(foe) - bb.Socket):0.00}");
    }
}
