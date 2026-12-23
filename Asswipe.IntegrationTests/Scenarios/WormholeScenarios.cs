using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Movement;
using Asswipe.Systems.Physics;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Wormholes;
using Asswipe.Shared.Weapons;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Opens a wormhole between the open ends of two arenas in different spaces and sends a player, a falling body, a shot and
/// something thrown through it.</summary>
public static class WormholeScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        var spaces = Sys<SpaceSystem>();
        var holes = Sys<WormholeSystem>();
        bool playing = sp.Play("Arena");
        foreach (var _ in Wait(0.5f)) yield return null;
        var player = sp.PlayerEntity;
        int slot = spaces.Open("Arena", mapInit: true, out string error);
        foreach (var _ in Wait(0.5f)) yield return null;
        Report.Check("load", playing && player.IsAlive() && slot > 0, $"{sp.LastError} {error}");
        if (!player.IsAlive() || slot <= 0) yield break;
        var others = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<CombatMovementComponent>(), (Entity e) => { if (e != player) others.Add(e); });
        foreach (var e in others) if (e.IsAlive()) sp.DespawnEntity(e);
        var middle = spaces.Map.Middle(slot);
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        Vector3D<double> At() => player.Get<TransformComponent>().Position;

        // Two machines with a part each. Only with power on both is there a mouth behind each of them.
        Entity Machine(Vector3D<double> mouth, Quaternion facing)
        {
            var made = ScenarioApp.C.PrototypeManager.SpawnFromPrototype("MachineShell");
            ref var at = ref made.Get<TransformComponent>();
            (at.Position, at.Rotation) = (mouth + Vector3.Transform(new Vector3(0, 0, 4.5f), facing).ToDouble(), facing);
            at.WorldMatrix = at.LocalMatrix;
            made.Get<MachineShellComponent>().Fittings.Add(new MachineFitting { At = new Vector2(0, 0.8f), State = FittingState.Fixed, Item = "WormholePartBlue" });
            made.Add(new MachineIndicatorStateComponent { Levels = [0f] });
            return made;
        }
        var here = Machine(new Vector3D<double>(28, 0, -4), Quaternion.Identity);
        var there = Machine(middle + new Vector3D<double>(28, 0, -4), turned);
        here.Get<MachineIndicatorStateComponent>().Levels[0] = 1.2f;
        foreach (var _ in Wait(0.5f)) yield return null;
        int half = holes.Open.Count;
        there.Get<MachineIndicatorStateComponent>().Levels[0] = 1.2f;
        foreach (var _ in Wait(1.5f)) yield return null;
        Report.Check("open", half == 0 && holes.Open.Count == 2 && here.Has<WormholeMouthComponent>() && there.Has<WormholeMouthComponent>(), $"{half} open with power on one, {holes.Open.Count} (counted from both sides) with power on both");
        if (holes.Open.Count != 2) yield break;
        var hole = holes.Open.First(h => spaces.SlotAt(h.Near.Center) == 0);

        // The machine stands in front of its mouth, so walk in from beside it.
        spaces.Cross(player, new Vector3D<double>(33, 0, -4), Quaternion.Identity);
        foreach (var _ in Wait(1f)) yield return null;
        var from = At();
        double jump = 0, height = 0;
        int through = 0;
        float lean = 1f, camera = 0f;
        for (float t = 0; t < 3f && (through == 0 || t < 1.5f); t += ScenarioApp.LastDelta)
        {
            if (through == 0) player.Get<CombatMovementComponent>().Velocity = -Vector3.UnitX * 4f;
            var before = At();
            yield return null;
            if (spaces.SlotOf(player) != 0 && through++ == 0) jump = (hole.Across(before, out _) - At()).Length;
            height = Math.Max(height, Math.Abs(At().Y));
            lean = MathF.Min(lean, CombatMovementSystem.UpOf(player).Y);
            if (through > 0) camera = MathF.Max(camera, (float)(RenderFrameContext.CameraPosition.ToDouble() - At()).Length);
        }
        foreach (var _ in Wait(0.5f)) yield return null;
        var after = At() - middle;
        Report.Check("walk", through > 0 && jump < 0.4 && height < 0.05 && lean > 0.99f && after.X < 25.2 && player.Get<CombatMovementComponent>().Grounded && player.Get<RagdollComponent>().Mode == RagdollMode.Animated,
            $"in from {from}, out at {after}; {jump:0.00} m in the step across, at most {height:0.000} m off the floor, up.Y at least {lean:0.000}, {player.Get<RagdollComponent>().Mode}");
        double inside = holes.Open.Min(h => (RenderFrameContext.CameraPosition.ToDouble() - h.Near.Center).Length - h.Radius);
        Report.Check("camera", camera < 6f && inside > 0, $"at most {camera:0.0} m from the player, {inside:0.00} m off the mouth");

        // Back again, falling: the whole body goes, and keeps falling.
        spaces.Cross(player, middle + new Vector3D<double>(22.8, 0, -4), Quaternion.Identity);
        foreach (var _ in Wait(0.5f)) yield return null;
        // Physics only starts 10 s after the game does.
        foreach (var _ in Wait(6f)) yield return null;
        bool falling = Sys<FallSystem>().StartFlail(player, new Vector3(7, 3, 0));
        for (float t = 0; t < 2f && spaces.SlotOf(player) != 0; t += ScenarioApp.LastDelta) yield return null;
        for (int i = 0; i < 3; i++) yield return null;
        int lost = 0, parts = 0;
        var ragdolls = Sys<RagdollSystem>();
        var physics = Sys<BepuPhysicsSystem>();
        if (ragdolls.Instances.TryGetValue(player, out var rig))
            foreach (var part in rig.Slots) if (part.Exists) { parts++; if ((physics.GetPose(part.Body.Handle).Position.ToDouble() - At()).Length > 2.5) lost++; }
        var mode = player.Get<RagdollComponent>().Mode;
        foreach (var _ in Wait(1.5f)) yield return null;
        Report.Check("fall", falling && spaces.SlotOf(player) == 0 && parts > 5 && lost == 0 && mode == RagdollMode.Active && Math.Abs(At().Y) < 0.6, $"at {At()}, {mode}, {lost} of {parts} parts left behind");

        // A shot at someone on the other side, along the line that light would take from them.
        var dummy = ScenarioApp.C.PrototypeManager.SpawnFromPrototype("SwordDummy");
        spaces.Cross(dummy, middle + new Vector3D<double>(22, 0, -4), Quaternion.Identity);
        foreach (var _ in Wait(1f)) yield return null;
        var damage = Sys<DamageSystem>();
        damage.TryGetColliderPose(dummy, "chest", out var chest, out var collider);
        var target = chest.Center;
        var way = Vector3.Normalize((middle + new Vector3D<double>(28, 0.3, -4) - target).ToFloat());
        var line = holes.Along(target, way, 8f);
        var last = line[^1];
        var muzzle = last.Origin + (last.Direction * last.Length).ToDouble();
        int hits = Sys<FirearmEffectsSystem>().LocalHits;
        var shot = new FirearmTriggerEvent(player, TriggerResult.Fired, muzzle.ToFloat(), -last.Direction, "Pistol9mm", 1);
        sp.RaiseLocalEvent(ref shot);
        Report.Check("shot", line.Count == 2 && spaces.SlotAt(muzzle) == 0 && collider != null && Sys<FirearmEffectsSystem>().LocalHits == hits + 1, $"{line.Count} pieces, from {muzzle} in space {spaces.SlotAt(muzzle)}: {Sys<FirearmEffectsSystem>().LocalHits - hits} hits");

        var throws = Sys<ThrowSystem>();
        throws.Projectiles.Add(new ThrownProjectile { Thrower = player, Position = muzzle, Velocity = -last.Direction * 25f });
        for (float t = 0; t < 2f && throws.Projectiles.Count > 0; t += ScenarioApp.LastDelta) yield return null;
        var landed = throws.Landed.LastOrDefault();
        Report.Check("throw", landed?.Hit?.Hit.Target == dummy, landed == null ? "never landed" : $"landed at {landed.Position - middle}");

        // Without power both mouths close.
        here.Get<MachineIndicatorStateComponent>().Levels[0] = 0f;
        for (int i = 0; i < 4; i++) yield return null;
        Report.Check("close", holes.Open.Count == 0 && !there.Has<WormholeMouthComponent>(), $"{holes.Open.Count} open");
        sp.Leave();
    }
}
