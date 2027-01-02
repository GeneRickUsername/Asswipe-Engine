using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Client.Systems.Maps;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
using Asswipe.Shared.YAML;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Input;
using Silk.NET.Maths;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;
using Input = Asswipe.Client.Engine.Input;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Walks the player of the Solar map, with the keyboard, from the street into every house of its town and up every flight of stairs.</summary>
[Scenario("settlement-entry", Small = true)]
public static class SettlementEntryScenarios
{
    private const float StreetFromDoor = 6f;
    private const float GroundFloor = 0.24f;

    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += LastDelta) yield return null;
    }

    private sealed class Walk
    {
        public readonly List<MovementMode> Modes = new();
        public bool OnFoot => Modes.All(m => m is MovementMode.Free or MovementMode.Airborne);
        public override string ToString() => string.Join(">", Modes.Take(12));
    }

    private static void Place(Entity player, Vector3D<double> at, Vector3 up, Vector3 facing)
    {
        var stands = Quaternion.Normalize(QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitY, up));
        Sys<SpaceSystem>().Cross(player, at, Quaternion.Concatenate(Quaternion.Conjugate(player.Get<TransformComponent>().Rotation), stands));
        ref var move = ref player.Get<CombatMovementComponent>();
        move.Velocity = Vector3.Zero;
        move.Mode = MovementMode.Free;
        move.Yaw = player.Get<AimComponent>().Yaw = CombatMovementSystem.YawOf(up, facing);
    }

    /// <summary>Holds W toward <paramref name="facing"/> until <paramref name="there"/>.</summary>
    private static IEnumerable Forward(Entity player, Vector3 up, Vector3 facing, float seconds, Func<bool> there, Walk walk)
    {
        Input.InjectKey(Key.W, true);
        for (float t = 0; t < seconds && !there(); t += LastDelta)
        {
            player.Get<AimComponent>().Yaw = CombatMovementSystem.YawOf(up, facing);
            yield return null;
            var mode = player.Get<CombatMovementComponent>().Mode;
            if (walk.Modes.Count == 0 || walk.Modes[^1] != mode) walk.Modes.Add(mode);
        }
        Input.InjectKey(Key.W, false);
    }

    private static IEnumerable WaitForPlan(Func<SettlementPlanner.Plan, bool> ready)
    {
        for (var watch = System.Diagnostics.Stopwatch.StartNew(); watch.Elapsed.TotalSeconds < 60;)
        {
            if (Town() is var town && town != Entity.Null && Sys<SettlementSystem>().TryGetPlan(town, out var plan) && ready(plan)) yield break;
            yield return null;
        }
    }

    private static Entity Town()
    {
        var town = Entity.Null;
        C.World.Query(new QueryDescription().WithAll<SettlementComponent>(), (Entity e) => town = e);
        return town;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Solar");
        foreach (var _ in WaitForPlan(p => p.Buildings.Count > 1)) yield return null;
        var town = Town();
        SettlementPlanner.Plan plan = null;
        if (town != Entity.Null) Sys<SettlementSystem>().TryGetPlan(town, out plan);
        var player = sp.PlayerEntity;
        Report.Check("town", playing && player.IsAlive() && plan is { Buildings.Count: > 1 }, $"{plan?.Buildings.Count} houses {sp.LastError}");
        if (plan is not { Buildings.Count: > 1 }) yield break;

        // One house of three floors, which the town does not always have, where the widest stands.
        string tall = plan.Buildings.MaxBy(b => b.Footprint.X).LotKey;
        town.Get<SettlementComponent>().Overrides = [new SettlementLotOverride { LotKey = tall, Action = SettlementLotAction.Swap, BuildingId = "CityMidriseBlock" }];
        foreach (var _ in WaitForPlan(p => p.Buildings.Any(b => b.LotKey == tall && b.BuildingId == "CityMidriseBlock"))) yield return null;
        Sys<SettlementSystem>().TryGetPlan(town, out plan);
        foreach (var _ in Wait(1f)) yield return null;

        foreach (var lot in plan.Buildings)
            foreach (var _ in Enter(player, lot)) yield return null;
        foreach (var _ in ClimbAll(player, plan, "stairs")) yield return null;

        // The same houses as crooked as the editor makes them in one go, with round doors.
        var protos = Sys<PrototypeManager>();
        foreach (var building in protos.EnumeratePrototypes<SettlementBuildingPrototype>())
        {
            building.House.Shape = HouseDesigns.Presets[^1].Shape;
            foreach (var opening in building.House.Openings) opening.Top = HouseTop.Round;
            Sys<SettlementSystem>().DesignChanged(building.ID);
        }
        foreach (var _ in Wait(1f)) yield return null;
        foreach (var kind in plan.Buildings.GroupBy(b => b.BuildingId))
            foreach (var _ in Enter(player, kind.First(), "enter.crooked")) yield return null;
        foreach (var _ in ClimbAll(player, plan, "stairs.crooked")) yield return null;
    }

    private static IEnumerable ClimbAll(Entity player, SettlementPlanner.Plan plan, string prefix)
    {
        foreach (var kind in plan.Buildings.GroupBy(b => b.BuildingId))
        {
            var spec = Sys<SettlementSystem>().SpecOf(kind.First());
            for (int i = 0; i < spec.Stairs.Length; i++)
                foreach (var _ in Climb(player, kind.First(), spec.Stairs[i], $"{prefix}.{kind.Key}.{i + 1}")) yield return null;
        }
    }

    private static IEnumerable Enter(Entity player, SettlementPlanner.BuildingLot lot, string prefix = "enter")
    {
        string id = $"{prefix}.{lot.LotKey}.{lot.BuildingId}";
        Vector3 up = Vector3.Transform(Vector3.UnitY, lot.Rotation), front = Vector3.Transform(Vector3.UnitZ, lot.Rotation);
        var found = Entity.Null;
        C.World.Query(new QueryDescription().WithAll<SettlementDoorComponent>(), (Entity e, ref SettlementDoorComponent d) =>
        {
            if ((d.HingePosition - lot.Position).Length < 7 && Vector3.Dot(Vector3.Transform(Vector3.UnitZ, d.BaseRotation), front) > 0.99f) found = e;
        });
        if (found == Entity.Null) { Report.Check(id, false, "no front door"); yield break; }

        var door = found.Get<SettlementDoorComponent>();
        var middle = door.HingePosition + Vector3.Transform(new Vector3(door.Width * 0.5f, 0f, 0f), door.BaseRotation).ToDouble();
        var start = middle + (front * StreetFromDoor).ToDouble();
        start += (up * (0.5f - (float)Sys<GroundSystem>().Over(start))).ToDouble();
        Place(player, start, up, -front);
        foreach (var _ in Wait(1f)) yield return null;

        float Along() => Vector3.Dot((player.Get<TransformComponent>().Position - middle).ToFloat(), front);
        var walk = new Walk();
        foreach (var _ in Forward(player, up, -front, 7f, () => Along() < -1.6f, walk)) yield return null;
        float over = Vector3.Dot((player.Get<TransformComponent>().Position - middle).ToFloat(), up);
        Report.Check(id, Along() < -1.2f && MathF.Abs(over) < 0.3f && walk.OnFoot, $"{-Along():0.00} m behind the door, {over:0.00} m over the floor, {walk}");

        // Verify the door's static collider moved 1:1 with the swung leaf (clear doorway, solid rotated leaf!)
        var openDoor = found.Get<SettlementDoorComponent>();
        var openRot = found.Get<TransformComponent>().Rotation;
        bool doorwayClear = !(C.WorldQuery.RaycastWorld(middle + (up * 1.1f + front * 0.6f).ToDouble(), -front, 1.2f, out var midHit) && midHit.Surface == found);
        var leafMid = openDoor.HingePosition + Vector3.Transform(new Vector3(openDoor.Width * 0.5f, openDoor.Height * 0.5f, 0f), openRot).ToDouble();
        var leafNormal = Vector3.Transform(Vector3.UnitZ, openRot);
        bool leafSolid = C.WorldQuery.RaycastWorld(leafMid + (leafNormal * 0.45f).ToDouble(), -leafNormal, 0.90f, out var leafHit) && leafHit.Surface == found;
        Report.Check($"{id}.door-collider", MathF.Abs(openDoor.OpenAngle) > 1.2f && doorwayClear && leafSolid,
            $"angle={openDoor.OpenAngle:0.00}rad clear={doorwayClear} leafSolid={leafSolid}");
        foreach (var _ in Wait(0.3f)) yield return null;
    }

    private static IEnumerable Climb(Entity player, SettlementPlanner.BuildingLot lot, SettlementMeshBuilder.Staircase stairs, string id)
    {
        Vector3 up = Vector3.Transform(Vector3.UnitY, lot.Rotation), front = Vector3.Transform(Vector3.UnitZ, lot.Rotation);
        Place(player, lot.Position + Vector3.Transform(stairs.Foot + new Vector3(0f, 0.4f, 0.15f), lot.Rotation).ToDouble(), up, front);
        foreach (var _ in Wait(0.5f)) yield return null;

        float High() => Vector3.Dot((player.Get<TransformComponent>().Position - lot.Position).ToFloat(), up);
        float Ahead() => Vector3.Dot((player.Get<TransformComponent>().Position - lot.Position).ToFloat(), front);
        var walk = new Walk();
        foreach (var _ in Forward(player, up, front, 6f, () => Ahead() > stairs.Head.Z + 0.4f, walk)) yield return null;
        Report.Check(id, MathF.Abs(High() - stairs.Head.Y) < 0.15f && walk.OnFoot, $"at {High():0.00} m of {stairs.Head.Y:0.00} m, {walk}");
    }
}
