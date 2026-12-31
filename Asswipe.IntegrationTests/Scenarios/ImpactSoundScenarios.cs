using Asswipe.Shared.Physics;
using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Audio;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Systems.Physics;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// What a body touches is heard (Arena, on the foe with its AI taken away): feet running up a wall step on it, a roll's
/// arms and back thud, and a limp body reports parts landing too softly to hurt. Every check prints a RESULT line (see
/// <see cref="ImpactSoundTests"/>).
/// </summary>
[Scenario("impact-sounds")]
public static class ImpactSoundScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static void Place(Entity e, Vector3 at, float yaw)
    {
        ref var t = ref e.Get<TransformComponent>();
        t.Position = new Vector3D<double>(at.X, at.Y, at.Z);
        t.Rotation = CombatMovementSystem.Orientation(Vector3.UnitY, yaw);
        ref var m = ref e.Get<CombatMovementComponent>();
        m.Velocity = Vector3.Zero; m.Yaw = yaw; m.Maneuver = Maneuver.None; m.Intent = default;
        if (!e.Has<TransformDirtyComponent>()) e.Add(new TransformDirtyComponent());
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 60; i++) yield return null;

        Entity foe = Entity.Null;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent, CombatMovementComponent, BodyComponent>(), (Entity e) => { if (foe == Entity.Null) foe = e; });
        Report.Check("foe", foe != Entity.Null);
        if (foe == Entity.Null) yield break;
        foe.Remove<AiComponent>();
        for (int i = 0; i < 60; i++) yield return null;

        var heard = Sys<CombatSoundSystem>().RecentContacts;
        var steps = Sys<FootstepSoundSystem>();
        Vector3 spot = foe.Get<TransformComponent>().Position.ToFloat();

        // The nearest wall around the foe, at chest height.
        float best = float.MaxValue, wallYaw = 0f;
        for (int i = 0; i < 8; i++)
        {
            float yaw = i * MathF.PI / 4f;
            var ahead = Vector3.Transform(Vector3.UnitZ, CombatMovementSystem.Orientation(Vector3.UnitY, yaw));
            if (ScenarioApp.C.WorldQuery.RaycastWorld(spot + Vector3.UnitY * 1.8f, ahead, 60f, out var hit) && MathF.Abs(hit.Normal.Y) < 0.1f
                && Vector3.Dot(hit.Normal, -ahead) > 0.95f && hit.Distance < best) { best = hit.Distance; wallYaw = yaw; }
        }
        Report.Check("wall.found", best < float.MaxValue, $"{best:0.0} m");
        if (best < float.MaxValue)
        {
            var ahead = Vector3.Transform(Vector3.UnitZ, CombatMovementSystem.Orientation(Vector3.UnitY, wallYaw));
            Place(foe, spot + ahead * MathF.Max(0f, best - 2.5f), wallYaw);
            for (int i = 0; i < 20; i++) yield return null;
            int before = steps.WallSteps;
            bool ran = false;
            for (float t = 0; t < 2.5f; t += ScenarioApp.LastDelta)
            {
                ref var m = ref foe.Get<CombatMovementComponent>();
                bool onWall = m.Mode == MovementMode.WallRun;
                ran |= onWall;
                m.Intent = new MovementIntent { Move = new Vector2(0f, 1f), Run = true, Jump = !ran && t > 0.25f && (int)(t * 10f) % 3 == 0 };
                yield return null;
            }
            Report.Check("wallrun.steps", ran && steps.WallSteps > before, $"ran {ran}, {steps.WallSteps - before} steps");
        }

        // A roll: arms, back or head meet the floor.
        Place(foe, spot, 0f);
        for (int i = 0; i < 60; i++) yield return null;
        heard.Clear();
        {
            ref var m = ref foe.Get<CombatMovementComponent>();
            var forward = Vector3.UnitZ;
            MovementManeuvers.StartRoll(ref m, forward, 5f, forward, -Vector3.UnitX, fromCrouch: false);
        }
        for (float t = 0; t < 1.5f; t += ScenarioApp.LastDelta) yield return null;
        var rolled = heard.Where(c => c.Body == foe && c.Zone is not (HitZone.Foot or HitZone.LowerLeg)).ToList();
        Report.Check("roll.contacts", rolled.Count > 0, string.Join(", ", rolled.Select(c => $"{c.Bone} {c.Speed:0.0}")));

        // Going limp: parts land that are far too soft to hurt, and are heard anyway.
        Place(foe, spot, 0f);
        for (int i = 0; i < 60; i++) yield return null;
        heard.Clear();
        float threshold = foe.Get<RagdollComponent>().ImpactThreshold;
        Sys<RagdollSystem>().EnterLimp(foe);
        for (float t = 0; t < 3f; t += ScenarioApp.LastDelta) yield return null;
        var limp = heard.Where(c => c.Body == foe).ToList();
        Report.Check("ragdoll.contacts", limp.Any(c => c.Speed < threshold),
            $"{limp.Count} touches, threshold {threshold}: " + string.Join(", ", limp.Select(c => $"{c.Bone} {c.Speed:0.0}")));
    }
}
