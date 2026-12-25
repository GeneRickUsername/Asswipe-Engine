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
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Movement;
using Silk.NET.Input;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Punches, kicks and swings a sword at someone while both float in a cargo hold without gravity.</summary>
public static class FloatStrikeScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static readonly string[] Limbs = ["hand.L", "hand.R", "foot.L", "foot.R"];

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

        foreach (var _ in Strike("punch", "Jab")) yield return null;
        foreach (var _ in Strike("kick", "KickChamber")) yield return null;
        foreach (var _ in Hit("punch.hits", 0.8f)) yield return null;
        Sys<WeaponGripSystem>().Give(p, "Sword");
        foreach (var _ in Strike("sword", "Guard_1Sword_LWindup")) yield return null;
        foreach (var _ in Hit("sword.hits", 1.2f)) yield return null;
        sp.Leave();
    }
}
