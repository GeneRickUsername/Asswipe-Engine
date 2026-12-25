using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.AI;
using Asswipe.Client.Systems.Animation;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Maps;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Input;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Blocks, punches, kicks and swings a sword at someone while both float in a cargo hold without gravity.</summary>
[Scenario("float-strikes", Small = true)]
public static class FloatStrikeScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static readonly string[] Limbs = ["hand.L", "hand.R", "foot.L", "foot.R"];
    static readonly string[] Turns = ["upper_arm.L", "upper_arm.R", "forearm.L", "forearm.R", "shin.L", "shin.R"];

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Hold");
        for (int i = 0; i < 20; i++) yield return null;
        var p = sp.PlayerEntity;
        Report.Check("load", playing && p.IsAlive() && p.Has<CombatActionComponent>(), sp.LastError ?? "");
        if (!playing || !p.IsAlive()) yield break;
        Sys<AiSystem>().Active = false;
        var spot = new Vector3(0, 3, 0);
        var foe = Sys<MapSystem>().SpawnCharacter("ArmoredFoe", (spot + Vector3.UnitZ * 1.5f).ToDouble(), MathF.PI, false);
        var bones = SkeletonHierarchy.BoneMap(p);
        CombatActionComponent Act() => p.Get<CombatActionComponent>();

        void Place(Entity e, Vector3 at, float yaw)
        {
            ref var t = ref e.Get<TransformComponent>();
            t.Position = at.ToDouble();
            t.Rotation = CombatMovementSystem.Orientation(Vector3.UnitY, yaw);
            ref var move = ref e.Get<CombatMovementComponent>();
            (move.Velocity, move.Yaw) = (Vector3.Zero, yaw);
            if (e.Has<FloatingComponent>()) e.Get<FloatingComponent>().Spin = Vector3.Zero;
            if (e.Has<AimComponent>()) (e.Get<AimComponent>().Yaw, e.Get<AimComponent>().Pitch) = (yaw, 0f);
        }
        float apart = 6f;
        IEnumerable Float(float seconds)
        {
            for (float t = 0; t < seconds; t += ScenarioApp.LastDelta)
            {
                Place(p, spot, 0f);
                if (foe.IsAlive()) Place(foe, spot + Vector3.UnitZ * apart, MathF.PI);
                yield return null;
            }
        }
        // The limbs around the body.
        Vector3[] Pose() => Limbs.Select(b => (SkeletonHierarchy.ComputeWorldMatrix(bones[b]).GetTranslation() - p.Get<TransformComponent>().Position).ToFloat()).ToArray();

        // Thrown at nobody: the limb that strikes gets to where the strike's pose has it, and comes back.
        IEnumerable Strike(string id, string start)
        {
            apart = 6f;
            foreach (var _ in Float(1.5f)) yield return null;
            var rest = Pose();
            bool floats = p.Get<CombatMovementComponent>().Mode == MovementMode.Float;
            var weapon = Sys<CombatActionSystem>().CurrentWeapon(p);
            p.Get<CombatActionComponent>().HoldToStrike = false; // the last press is over: nothing is a feint
            Sys<PoseGraphSystem>().GoTo(p, ref p.Get<CombatActionComponent>(), weapon, weapon.PoseIndex(start), chained: false);
            float off = float.NaN, went = 0f, step = 0f, longest = 0f;
            var last = rest;
            for (float t = 0; t < 3f && Act().State != CombatActionState.Idle; t += ScenarioApp.LastDelta)
            {
                foreach (var _ in Float(1e-6f)) yield return null;
                var now = Pose();
                step = MathF.Max(step, now.Zip(last, Vector3.Distance).Max());
                longest = MathF.Max(longest, ScenarioApp.LastDelta);
                last = now;
                if (Act().State != CombatActionState.Active) continue;
                var attack = CombatRules.CurrentAttack(weapon, Act());
                int limb = Array.IndexOf(Limbs, AttackAnimationSystem.EffectorBone(AttackAnimationSystem.LimbOf(p, attack)));
                went = MathF.Max(went, Vector3.Distance(now[limb], rest[limb]));
                if (Sys<AttackAnimationSystem>().TryStrikeLimb(p, attack, AttackAnimationSystem.PoseReach(Act()), out _, out var tip))
                    off = Vector3.Distance(now[limb], (tip - p.Get<TransformComponent>().Position).ToFloat());
            }
            foreach (var _ in Float(1.5f)) yield return null;
            float back = Pose().Zip(rest, Vector3.Distance).Max();
            string how = $"limb went {went:0.00} m, {off:0.00} m off the strike's pose, at most {step:0.00} m in a frame of up to {longest * 1000f:0} ms, then {back:0.00} m from the floating pose";
            Report.Check(id, floats && went > 0.3f && off < 0.12f, how);
            Report.Check(id + ".back", back < 0.05f && Act().State == CombatActionState.Idle, how);
        }

        // Blocking puts the body in the guard's pose, and it floats again afterwards. Holding on keeps it floating.
        IEnumerable Block(string id)
        {
            apart = 6f;
            foreach (var _ in Float(1.5f)) yield return null;
            var rest = Pose();
            // How far (degrees) the arms and shins are from the guard's pose, at most. LegAlignmentSystem turns the thighs.
            float Off()
            {
                var lookup = new PoseLookup(Sys<PoseCache>(), Sys<AnimationEvaluationSystem>().GetBakedPoses(p));
                var guard = CombatRules.GuardNodeOf(Sys<CombatActionSystem>().CurrentWeapon(p), Act());
                if (guard == null || !lookup.TryGet(guard.Pose, out var pose)) return float.NaN;
                float off = 0f;
                foreach (string bone in Turns)
                    if (pose.TryFind(bone, out int i))
                        off = MathF.Max(off, 2f * MathF.Acos(MathF.Min(1f, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(bones[bone].Get<TransformComponent>().Rotation), Quaternion.Normalize(pose.Samples[i].Rotation))))) * 180f / MathF.PI);
                return off;
            }
            float floating = Off();
            Input.InjectKey(Key.F, true);
            foreach (var _ in Float(1f)) yield return null;
            bool grips = p.Get<CombatMovementComponent>().Intent.Grip, guards = Act().Blocking;
            float held = Pose().Zip(rest, Vector3.Distance).Max();
            Input.InjectKey(Key.F, false);
            Report.Check(id + ".grab", grips && !guards && held < 0.05f, $"grab held: grips {grips}, blocks {guards}, {held:0.00} m from the floating pose");
            p.Get<CombatActionComponent>().Intent.Block = true;
            foreach (var _ in Float(1.5f)) yield return null;
            float blocking = Off();
            bool blocks = Act().Blocking && p.Get<CombatMovementComponent>().Mode == MovementMode.Float;
            p.Get<CombatActionComponent>().Intent.Block = false;
            foreach (var _ in Float(1.5f)) yield return null;
            float back = Pose().Zip(rest, Vector3.Distance).Max();
            string how = $"{floating:0} degrees off the guard floating, {blocking:0} blocking, then {back:0.00} m from the floating pose";
            Report.Check(id, blocks && floating > 25f && blocking < 5f, how);
            Report.Check(id + ".back", !Act().Blocking && back < 0.05f, how);
        }

        // Nobody presses anything: a blow on its way is blocked.
        IEnumerable Guarded(string id)
        {
            apart = 0.8f;
            foreach (var _ in Float(1f)) yield return null;
            bool blocked = false;
            int blows = 0;
            for (float t = 0; t < 8f && !blocked; t += ScenarioApp.LastDelta)
            {
                if (foe.Get<CombatActionComponent>().State == CombatActionState.Idle) { foe.Get<CombatActionComponent>().Intent.Heavy = true; blows++; }
                foreach (var _ in Float(1e-6f)) yield return null;
                blocked = Act().Blocking;
            }
            for (float t = 0; t < 3f && foe.Get<CombatActionComponent>().State != CombatActionState.Idle; t += ScenarioApp.LastDelta)
                foreach (var _ in Float(1e-6f)) yield return null;
            Report.Check(id, blocked && !Act().Intent.Block, $"blocked {blocked} after {blows} blow(s): {Act().Defense}");
        }

        // A press of the attack button at someone in reach lands.
        IEnumerable Hit(string id, float distance)
        {
            apart = distance;
            foreach (var _ in Float(1f)) yield return null;
            bool hit = false;
            Input.InjectMouseButton(MouseButton.Left, true);
            for (float t = 0; t < 3f && !hit; t += ScenarioApp.LastDelta)
            {
                foreach (var _ in Float(1e-6f)) yield return null;
                hit = Act().HitThisSwing?.Contains(foe) == true;
            }
            Input.InjectMouseButton(MouseButton.Left, false);
            foreach (var _ in Float(1.5f)) yield return null;
            Report.Check(id, hit, $"{Act().State}, hit {hit}");
        }

        foreach (var _ in Block("block")) yield return null;
        foreach (var _ in Strike("punch", "Jab")) yield return null;
        foreach (var _ in Strike("kick", "KickChamber")) yield return null;
        foreach (var _ in Guarded("block.auto")) yield return null;
        foreach (var _ in Hit("punch.hits", 0.8f)) yield return null;
        Sys<WeaponGripSystem>().Give(p, "Sword");
        foreach (var _ in Block("sword.block")) yield return null;
        foreach (var _ in Strike("sword", "Guard_1Sword_LWindup")) yield return null;
        foreach (var _ in Hit("sword.hits", 1.2f)) yield return null;
        sp.Leave();
    }
}
