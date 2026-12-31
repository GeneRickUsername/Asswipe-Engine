using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Ground;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Gravity;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Systems.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Dead bodies fall asleep where they come to rest, keep their pose, and wake when hit, when their floor goes and when
/// gravity changes. Every check prints a RESULT line (see <see cref="CorpseTests"/>).
/// </summary>
[Scenario("corpses")]
public static class CorpseScenarios
{
    const float Step = 1f / 60f;
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();
    static bool Asleep(Entity e) => e.Get<RagdollComponent>().AtRest;

    static IEnumerable Frames(int count)
    {
        for (int i = 0; i < count; i++) yield return null;
    }

    /// <summary>Plays on without drawing, which is slow on a machine with no graphics card.</summary>
    static void Tick(int count = 1)
    {
        var systems = ScenarioApp.C.SystemRegistry;
        for (int i = 0; i < count; i++)
        {
            systems.RunMain(Step);
            systems.RunPhysics(Step);
            systems.RunPostPhysics(Step);
        }
    }

    /// <summary>Plays on until the body sleeps, 10 s at most.</summary>
    static void TickUntilAsleep(Entity e)
    {
        for (int i = 0; i < 600 && !Asleep(e); i++) Tick();
    }

    static Vector3D<double> Hips(Entity e) => Sys<RagdollSystem>().TryGetRootBodyPose(e, out var at, out _) ? at : default;

    /// <summary>The farthest any bone is from its physics body (m).</summary>
    static double Off(Entity e)
    {
        double most = 0;
        foreach (var slot in Sys<RagdollSystem>().Instances[e].Slots)
        {
            var bone = BoneColliderMath.GetWorldPose(slot.Bone.Get<TransformComponent>().WorldMatrix, slot.Def);
            most = Math.Max(most, (bone.Center - Sys<BepuPhysicsSystem>().GetPose(slot.Body.Handle).Position).Length);
        }
        return most;
    }

    public static IEnumerator Run()
    {
        foreach (var _ in Frames(5)) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        foreach (var _ in Frames(10)) yield return null;
        // The engine holds physics off for its first 10 s; there is nothing to wait for here.
        typeof(Core).GetField("_elapsedTime", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(ScenarioApp.C, 11.0);

        var brains = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<AiComponent>(), (Entity e) => brains.Add(e));
        foreach (var e in brains) e.Remove<AiComponent>();
        var (ragdolls, bepu, body, maps) = (Sys<RagdollSystem>(), Sys<BepuPhysicsSystem>(), Sys<BodySystem>(), Sys<MapSystem>());
        var from = sp.PlayerEntity.Get<TransformComponent>().Position;
        Entity Spawn(Vector3D<double> at)
        {
            var e = maps.SpawnCharacter("ArmoredFoe", at, 0f, false);
            if (e.Has<AiComponent>()) e.Remove<AiComponent>();
            return e;
        }

        var corpse = Spawn(from + new Vector3D<double>(5, 0.2, 0));
        foreach (var _ in Frames(4)) yield return null;
        body.Kill(corpse, "test");
        double off = 0;
        for (int i = 0; i < 40; i++)
        {
            Tick();
            if (corpse.Get<RagdollComponent>().PhysicsWeight >= 1f && ragdolls.Instances.ContainsKey(corpse)) off = Math.Max(off, Off(corpse));
        }
        Report.Check("bones.follow", off is > 0 and < 0.001, $"falling, a bone is at most {off * 1000:0.000} mm from its body");

        TickUntilAsleep(corpse);
        Report.Check("sleeps", Asleep(corpse) && ragdolls.TotalDynamicBodies == 0, $"asleep {Asleep(corpse)}, {ragdolls.TotalDynamicBodies} ragdoll bodies counted");
        var lies = Hips(corpse);
        off = 0;
        bool stayed = true;
        for (int i = 0; i < 40; i++) { Tick(); off = Math.Max(off, Off(corpse)); stayed &= Asleep(corpse); }
        Report.Check("pose.holds", stayed && off < 0.001 && (Hips(corpse) - lies).Length < 1e-6, $"slept on {stayed}, a bone at most {off * 1000:0.000} mm from its body");

        var bystander = Spawn(lies + new Vector3D<double>(1.4, 0.2, 0));
        foreach (var _ in Frames(4)) yield return null; // its skeleton loads
        Tick(30);
        Report.Check("bystander", ragdolls.HasProxy(bystander) && Asleep(corpse), $"someone stands next to it {ragdolls.HasProxy(bystander)}, still asleep {Asleep(corpse)}");
        ScenarioApp.C.World.Destroy(bystander);
        yield return null;

        // ------------------------------------------------------------------ what wakes it
        lies = Hips(corpse);
        ragdolls.ApplyImpulse(corpse, "chest", new Vector3(0f, 60f, 200f), lies);
        foreach (var _ in Frames(3)) yield return null;
        bool woke = !Asleep(corpse);
        Tick(20);
        double moved = (Hips(corpse) - lies).Length;
        Report.Check("wakes.hit", woke && moved > 0.1 && Off(corpse) < 0.001, $"awake {woke}, moved {moved:0.00} m");
        TickUntilAsleep(corpse);
        Report.Check("sleeps.again", Asleep(corpse));

        var top = from + new Vector3D<double>(5, 6, 8);
        var floor = bepu.AddStaticBox(top, new Vector3(6f, 0.5f, 6f));
        var high = Spawn(top + new Vector3D<double>(0, 0.4, 0));
        foreach (var _ in Frames(4)) yield return null;
        body.Kill(high, "test");
        TickUntilAsleep(high);
        bool slept = Asleep(high);
        lies = Hips(high);
        bepu.RemoveStatic(floor);
        Tick(60);
        Report.Check("wakes.floor", slept && lies.Y - Hips(high).Y > 1, $"slept {slept}, fell {lies.Y - Hips(high).Y:0.00} m when its floor went");

        TickUntilAsleep(corpse);
        slept = Asleep(corpse);
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<GravityBoxComponent>(), (ref GravityBoxComponent box) => box.Strength = 0f);
        foreach (var _ in Frames(3)) yield return null; // the gravity machines are read again
        Tick(120);
        Report.Check("wakes.gravity", slept && !Asleep(corpse), $"slept {slept}, asleep without gravity {Asleep(corpse)}");

        // ------------------------------------------------------------------ a planet keeps its ground under what sleeps
        sp.Leave();
        foreach (var _ in Frames(5)) yield return null;
        sp.Play("Sky");
        foreach (var _ in Frames(10)) yield return null;
        var ground = Sys<GroundSystem>();
        var planet = ground.Nearest(default, out var frame);
        Report.Check("planet", planet != Entity.Null);
        if (planet == Entity.Null) yield break;
        var (sim, places) = (ScenarioApp.C.PhysicsContext.Simulation, ScenarioApp.C.PhysicsContext.Places);
        // Out of reach of the ground the player keeps.
        var way = sp.PlayerEntity.Get<TransformComponent>().Position - frame.Middle;
        var at = frame.Middle + way + Vector3D.Normalize(Vector3D.Cross(way, new Vector3D<double>(0.3, 0.2, 1))) * 150;
        Vector3D<double> up = Vector3D.Normalize(at - frame.Middle);
        at += up * (1 - ground.Over(at));
        var shape = new Box(0.6f, 0.6f, 0.6f);
        var crate = sim.Bodies.Add(BodyDescription.CreateDynamic(new RigidPose(places.In(at)), shape.ComputeInertia(5f), sim.Shapes.Add(shape), 0.01f));
        var tiles = Sys<GroundColliderSystem>();
        tiles.Update(Step);
        for (int i = 0; i < 40; i++) { System.Threading.Thread.Sleep(50); tiles.Update(0f); }
        for (int i = 0; i < 600 && sim.Bodies[crate].Awake; i++) { bepu.Update(Step); tiles.Update(Step); }
        slept = !sim.Bodies[crate].Awake;
        stayed = true;
        for (int i = 0; i < 480; i++) { bepu.Update(Step); tiles.Update(Step); stayed &= !sim.Bodies[crate].Awake; }
        double over = ground.Over(places.Out(sim.Bodies[crate].Pose.Position));
        Report.Check("planet.ground-stays", slept && stayed && over is > 0 and < 1, $"slept {slept}, on for 8 s {stayed}, {over:0.00} m over the ground");
    }
}
