using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Body;
using Asswipe.Systems.Physics;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Takes one leg off someone in the Arena and then the other, watches them hop and crawl, and bolts two new ones on.</summary>
[Scenario("legs")]
public static class LegScenarios
{
    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        for (int i = 0; i < 60; i++) yield return null;
        var player = sp.PlayerEntity;
        var foe = Entity.Null;
        C.World.Query(new QueryDescription().WithAll<AiComponent, CombatActionComponent, BodyComponent>(), (Entity e) => { if (foe == Entity.Null) foe = e; });
        Report.Check("load", playing && foe != Entity.Null, sp.LastError ?? "");
        if (foe == Entity.Null) yield break;
        foe.Remove<AiComponent>();
        for (float t = 0; t < 1f; t += LastDelta) yield return null;

        var tools = new Dictionary<string, Entity>();
        var made = new List<string>();
        Wound? cut = null;
        void Treat(string bone, params string[] with)
        {
            foreach (string tool in with)
            {
                if (!tools.TryGetValue(tool, out var held) || !held.IsAlive()) tools[tool] = held = C.PrototypeManager.SpawnFromPrototype(tool);
                cut = foe.Has<WoundsComponent>() ? foe.Get<WoundsComponent>().List.All.FirstOrDefault(w => w.Bone == bone && w.HasLocal && w.Type.ID == "Cut") : null;
                Sys<DamageSystem>().TryGetColliderPose(foe, bone, out var pose, out _);
                var point = cut != null ? Vector3.Transform(cut.Local, SkeletonHierarchy.BoneMap(foe)[bone].Get<TransformComponent>().WorldMatrix.ToFloat()) : pose.Center.ToFloat();
                if (Sys<SurgerySystem>().Find(player, held, foe, bone, point.ToDouble(), Vector3.UnitX) is not { } aim) { made.Add($"nothing with {tool} on {bone}"); continue; }
                Sys<SurgerySystem>().Finish(player, held, aim, 0);
                made.Add(aim.Step.ID);
            }
        }
        Vector3 At(string bone) => BalanceScenarios.Bone(foe, bone) - foe.Get<TransformComponent>().Position.ToFloat();
        bool Up() => foe.Get<RagdollComponent>().Mode == RagdollMode.Animated && !foe.Get<HitReactionComponent>().KnockedDown;
        string How()
        {
            var lost = foe.Has<LostLegsComponent>() ? foe.Get<LostLegsComponent>() : new LostLegsComponent();
            return $"hop {lost.Hop:0.0}, crawl {lost.Crawl:0.0}, hips {At("hips").Y:0.00}, head {At("head").Y:0.00}, {foe.Get<RagdollComponent>().Mode}, {foe.Get<CombatMovementComponent>().Mode}, down {foe.Get<HitReactionComponent>().KnockedDown}, speed x{foe.Get<CombatMovementComponent>().SpeedFactor:0.00}: {string.Join(" ", made)}";
        }
        // The operation hurts enough to faint. That is another matter, and so is the blood it costs.
        void Calm()
        {
            Hold();
            Sys<NerveSystem>().Restore(foe);
            Sys<CirculationSystem>().Restore(foe);
            Sys<HitReactionSystem>().Revive(foe);
            if (foe.Get<RagdollComponent>().Mode != RagdollMode.Animated) Sys<RagdollSystem>().ExitRagdoll(foe, 0.01f);
        }
        void Hold() { foe.Get<CirculationComponent>().Bleeds?.Clear(); }
        float went = 0f, lowest = 0f, highest = 0f;
        IEnumerable Go(float seconds, float along)
        {
            Vector3 from = foe.Get<TransformComponent>().Position.ToFloat();
            (lowest, highest) = (float.MaxValue, float.MinValue);
            for (float t = 0; t < seconds; t += LastDelta)
            {
                Hold();
                foe.Get<CombatMovementComponent>().Intent = new MovementIntent { Move = new Vector2(0f, along), Run = true, Jump = false };
                (lowest, highest) = (MathF.Min(lowest, At("hips").Y), MathF.Max(highest, At("hips").Y));
                yield return null;
            }
            went = Vector3.Distance(from, foe.Get<TransformComponent>().Position.ToFloat());
        }

        // ------------------------------------------------------------------ one leg
        Treat("thigh.L", "ClothPile", "Scalpel", "MetalSaw");
        Calm();
        foreach (var _ in Go(1.5f, 0f)) yield return null;
        var palette = foe.Get<SkinnedMeshComponent>().FinalBoneMatrices;
        bool hidden = palette[SkeletonHierarchy.BoneMap(foe)["foot.L"].Get<BoneComponent>().BoneIndex].GetDeterminant() < 1e-6f;
        int loose = 0;
        C.World.Query(new QueryDescription().WithAll<BodyPartComponent>(), (ref BodyPartComponent part) => { if (part.Slot == PartSlot.Leg) loose++; });
        Vector3 foot = Vector3.Transform(At("foot.R"), Quaternion.Inverse(foe.Get<TransformComponent>().Rotation));
        Report.Check("one.off", LimbSystem.StateOf(foe, Limb.LegL) == LimbState.Gone && hidden && loose == 1, $"hidden {hidden}, {loose} loose; {How()}");
        Report.Check("one.stands", Up() && foe.Has<LostLegsComponent>() && foe.Get<LostLegsComponent>().Hop == 1f && At("hips").Y > 0.7f && MathF.Abs(foot.X) < 0.1f, $"foot at {foot}; {How()}");

        foreach (var _ in Go(2.5f, 1f)) yield return null;
        Report.Check("one.hops", Up() && went > 0.5f && highest > 1f, $"{went:0.00} m in 2.5 s, hips {lowest:0.00} to {highest:0.00}; {How()}");
        foreach (var _ in Go(1f, 0f)) yield return null;

        int steps = Sys<BalanceSystem>().StepCount;
        Sys<BalanceSystem>().Push(foe, new Vector3(0.9f, 0f, 0.6f));
        foreach (var _ in Go(1.5f, 0f)) yield return null;
        Report.Check("one.pushed", Up() && Sys<BalanceSystem>().StepCount > steps, $"{Sys<BalanceSystem>().StepCount - steps} steps; {How()}");

        // ------------------------------------------------------------------ with a crutch
        float slow = foe.Get<CombatMovementComponent>().SpeedFactor;
        var crutch = C.PrototypeManager.SpawnFromPrototype("Crutch");
        var hand = HandsSystem.All(foe).First(h => h.Get<HandComponent>().Left);
        var held = hand.Get<HandComponent>().Held;
        hand.Get<HandComponent>().Held = crutch;
        foreach (var _ in Go(0.3f, 0f)) yield return null;
        steps = Sys<BalanceSystem>().StepCount;
        // Toward the crutch, which is where the missing leg would have caught it.
        Sys<BalanceSystem>().Push(foe, Vector3.Transform(Vector3.UnitX * 0.9f, foe.Get<TransformComponent>().Rotation));
        foreach (var _ in Go(1f, 0f)) yield return null;
        Report.Check("one.crutch", Up() && foe.Get<CombatMovementComponent>().SpeedFactor > slow + 0.2f && Sys<BalanceSystem>().StepCount == steps,
            $"{Sys<BalanceSystem>().StepCount - steps} steps, speed x{slow:0.00} without; {How()}");
        hand.Get<HandComponent>().Held = held;
        Sys<BalanceSystem>().DespawnEntity(crutch);

        // ------------------------------------------------------------------ none
        made.Clear();
        Treat("thigh.R", "ClothPile", "Scalpel", "MetalSaw");
        Calm();
        foreach (var _ in Go(1.5f, 0f)) yield return null;
        Report.Check("none.lies", Up() && foe.Has<LostLegsComponent>() && foe.Get<LostLegsComponent>().Crawl == 1f && At("hips").Y < 0.3f && At("chest").Y < 0.5f && At("head").Y > 0.1f, $"chest {At("chest").Y:0.00}, hand {At("hand.L").Y:0.00}; {How()}");
        foreach (var _ in Go(2.5f, 1f)) yield return null;
        Report.Check("none.crawls", Up() && went is > 0.3f and < 3f, $"{went:0.00} m in 2.5 s; {How()}");

        // ------------------------------------------------------------------ two machine legs
        made.Clear();
        Treat("thigh.L", "MachineLeg", "Screwdriver");
        Treat("thigh.R", "MachineLeg", "Screwdriver");
        Calm();
        foreach (var _ in Go(2.5f, 0f)) yield return null;
        Report.Check("machine", Up() && !foe.Has<LostLegsComponent>() && At("hips").Y > 0.7f, How());
        sp.Leave();
    }
}
