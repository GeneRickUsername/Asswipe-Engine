using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.AI;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>A creature on six legs in the Arena: it walks up to the player and bites. Every check prints a RESULT line.</summary>
[Scenario("creature-walk", Small = true)]
public static class CreatureWalkScenarios
{
    private static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("walk.arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 10; i++) yield return null;

        var player = sp.PlayerEntity;
        // The dummies would stand in its way.
        var others = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<CombatMovementComponent>(), (Entity e) => { if (e != player) others.Add(e); });
        foreach (var e in others) sp.DespawnEntity(e);
        var brains = Sys<AiSystem>();
        brains.Active = false;
        var place = player.Get<TransformComponent>().Position + new Vector3D<double>(6, 0, 0);
        var crawler = ScenarioApp.C.PrototypeManager.SpawnFromPrototype("ClayCrawler");
        crawler.Get<TransformComponent>().Position = place;
        if (!crawler.Has<TransformDirtyComponent>()) crawler.Add(new TransformDirtyComponent());
        // It has to look the player's way first.
        crawler.Get<CombatMovementComponent>().Yaw = -MathF.PI / 2f;
        for (int i = 0; i < 600 && !(crawler.Get<BodyComponent>().Spawned && crawler.Has<ProceduralLocomotionComponent>()); i++) yield return null;
        bool built = crawler.Has<ProceduralLocomotionComponent>() && crawler.Get<ProceduralLocomotionComponent>().Limbs.Count == 6;
        Report.Check("walk.legs", built, "");
        if (!built) yield break;
        for (int i = 0; i < 20; i++) yield return null;

        var bones = SkeletonHierarchy.BoneMap(crawler);
        var limbs = crawler.Get<ProceduralLocomotionComponent>().Limbs;
        Vector3D<double> At(string bone) => bones[bone].Get<TransformComponent>().WorldMatrix.GetTranslation();
        var lengths = limbs.ToDictionary(l => l.EndEffectorBone, l => l.RestLocalOffset.Y);
        double Ground() => crawler.Get<TransformComponent>().Position.Y;
        double worst = limbs.Max(l => Math.Abs(At(l.EndEffectorBone).Y - Ground() - lengths[l.EndEffectorBone]));
        Report.Check("walk.stands", worst < 0.04, $"a foot is {worst * 100:0.0} cm off the ground");

        brains.Active = true;

        // Walking: feet on the ground stay where they are, at least three at a time, and nothing comes apart.
        // Where each foot came down, and where it is now.
        Dictionary<string, Vector3D<double>> last = new(), now = new();
        float slid = 0f, off = 0f, lifted = 0f, steps = 0, fewest = 99;
        double head = At("head").Y - Ground(), nod = 0;
        var start = crawler.Get<TransformComponent>().Position;
        var damage = Sys<CreatureBlowSystem>();
        for (float t = 0; t < 12f && damage.RecentHits.Count == 0; t += ScenarioApp.LastDelta)
        {
            yield return null;
            if (!SkeletonHierarchy.IsAlive(crawler)) break;
            var loco = crawler.Get<ProceduralLocomotionComponent>();
            bool walking = loco.StrideAmount > 0.95f && loco.MoveSpeed > 0.5f;
            int down = 0;
            foreach (var limb in limbs)
            {
                var foot = At(limb.EndEffectorBone);
                double height = foot.Y - Ground() - lengths[limb.EndEffectorBone];
                float phase = (loco.CurrentPhase + limb.PhaseOffset) % 1f;
                bool stands = phase is > 0.05f and < 0.45f;
                if (phase < 0.5f) down++;
                if (walking && stands)
                {
                    off = MathF.Max(off, (float)Math.Abs(height));
                    last.TryAdd(limb.EndEffectorBone, foot);
                    now[limb.EndEffectorBone] = foot;
                }
                else if (last.Remove(limb.EndEffectorBone, out var landed)) { slid += (float)(now[limb.EndEffectorBone] - landed).Length; steps++; }
                if (walking) lifted = MathF.Max(lifted, (float)height);
            }
            if (walking) fewest = MathF.Min(fewest, down);
            nod = Math.Max(nod, Math.Abs(At("head").Y - Ground() - head));
        }
        double went = (crawler.Get<TransformComponent>().Position - start).Length;
        Report.Check("walk.goes", went > 2.5 && steps > 10, $"went {went:0.0} m");
        Report.Check("walk.feet", slid / MathF.Max(steps, 1f) < 0.06f && off < 0.06f && lifted > 0.04f && fewest >= 3,
            $"{steps} steps that slide {slid / MathF.Max(steps, 1f) * 100:0.0} cm, {off * 100:0.0} cm off the ground, lifted {lifted * 100:0.0} cm, {fewest} feet down");
        Report.Check("walk.whole", nod < 0.35, $"head moves {nod * 100:0} cm up or down");
        for (float t = 0; t < 1f; t += ScenarioApp.LastDelta) yield return null;
        var hit = damage.RecentHits.FirstOrDefault();
        Report.Check("walk.bites", damage.RecentHits.Count > 0 && hit.Hit.Target == player, $"{damage.RecentHits.Count} bites, {hit.Hit.Bone}: {hit.Result}");
        Report.Check("walk.on-its-feet", !crawler.Has<DeadComponent>() && !crawler.Get<HitReactionComponent>().KnockedDown, "");
    }
}
