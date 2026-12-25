using Silk.NET.Maths;
using Asswipe.Shared.Physics;
using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Blocks;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Data.Items;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Systems.Building;
using Asswipe.Client.Systems.Building;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Engine.Extensions;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Plays the Station map: its rooms, its airlock, standing on blocks and breaking them.</summary>
[Scenario("blocks")]
public static class BlockScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static Entity Find(QueryDescription query, Func<Entity, bool> fits)
    {
        Entity found = Entity.Null;
        ScenarioApp.C.World.Query(in query, (Entity e) => { if (found == Entity.Null && fits(e)) found = e; });
        return found;
    }

    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    /// <summary>A plate from two rods up on the floor of the west room, down again, and a ship of one block on bare ground.</summary>
    static IEnumerable Building(Entity player, Entity station)
    {
        var input = Sys<BuildInputSystem>();
        var hands = Sys<HandsSystem>();
        var world = ScenarioApp.C.World;
        var grid = station.Get<BlockGridComponent>().Grid;
        string did = "";

        IEnumerable Take(string id)
        {
            if (HandsSystem.Held(HandsSystem.Active(player)) is var had && had != Entity.Null) { hands.LetGo(player, had); Sys<BuildingSystem>().DespawnEntity(had); }
            if (id.Length == 0) yield break;
            var item = ScenarioApp.C.PrototypeManager.SpawnFromPrototype(id);
            item.Get<TransformComponent>().Position = player.Get<TransformComponent>().Position + new Silk.NET.Maths.Vector3D<double>(0, 1, 0);
            Sys<HandReachSystem>().Grab(player, item);
            for (int i = 0; i < 240 && HandReachSystem.Busy(player); i++) yield return null;
        }
        // Looks at the floor half a metre from the feet and does whatever step fits there.
        Vector3 feet = player.Get<TransformComponent>().Position.ToFloat();
        Vector3 target = new(MathF.Floor(feet.X) + 0.5f, 0f, MathF.Floor(feet.Z) + 1.5f), eye = target + new Vector3(0f, 1.6f, 0f), aside = Vector3.Zero;
        BlockCell cell = BlockCell.At(BlockGridSystem.ToGrid(station.Get<TransformComponent>(), (target + new Vector3(0f, 0.5f, 0f)).ToDouble()));
        string Step()
        {
            if (input.Find(player, (eye + aside).ToDouble(), -Vector3.UnitY) is not { } aim) { did += " nothing"; return grid.IdOf(grid[cell]); }
            did += $" {aim.Move.Id}";
            for (int i = 0; i < 60 && input.Work(player, aim, 0.5f) is > 0f and < 1f; i++) { }
            return grid.IdOf(grid[cell]);
        }
        int Stock(string material)
        {
            int count = 0;
            world.Query(new QueryDescription().WithAll<BuildMaterialComponent>(), (ref BuildMaterialComponent m) => count += m.Material == material ? m.Count : 0);
            return count;
        }

        // A master, so that no step goes wrong here.
        Sys<BuildSkillSystem>().AddComponent(player, new SkillsComponent { Skills = new() { ["Construction"] = 100 } });
        foreach (var _ in Take("MetalRod")) yield return null;
        int rods = Stock("MetalRod");
        bool frame = Step() == "Rods" && Step() == "Frame" && Stock("MetalRod") == rods - 4;
        foreach (var _ in Take("MetalSheet")) yield return null;
        int sheets = Stock("MetalSheet");
        bool plate = Step() == "LoosePlate" && Stock("MetalSheet") == sheets - 1;
        foreach (var _ in Take("WeldingTorch")) yield return null;
        // Around its four edges.
        string welded = "";
        foreach (var edge in new[] { Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitX, -Vector3.UnitZ })
        {
            plate &= welded != "Plate";
            aside = edge * 0.4f;
            welded = Step();
        }
        plate &= welded == "Plate";
        Report.Check("build.up", frame && plate, $"frame {frame}, plate {plate}:{did}");

        did = "";
        bool cut = true;
        foreach (var edge in new[] { Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitX, -Vector3.UnitZ })
        {
            aside = edge * 0.4f;
            cut &= Step() == "LoosePlate";
        }
        aside = Vector3.Zero;
        foreach (var _ in Take("Crowbar")) yield return null;
        sheets = Stock("MetalSheet");
        bool pried = Step() == "Frame" && Stock("MetalSheet") == sheets + 1;
        foreach (var _ in Take("MetalSaw")) yield return null;
        bool sawn = Step() == "Rods" && Stock("MetalScrap") == 4;
        foreach (var _ in Take("")) yield return null;
        bool gone = Step() == "";
        Report.Check("build.down", cut && pried && sawn && gone, $"cut {cut}, pried {pried}, sawn {sawn}, gone {gone}:{did}");

        var building = Sys<BuildingSystem>();
        foreach (var _ in Take("HammerItem")) yield return null;
        var sheet = ScenarioApp.C.PrototypeManager.SpawnFromPrototype("MetalSheet");
        sheet.Get<TransformComponent>().Position = (feet + Vector3.UnitX).ToDouble();
        sheets = Stock("MetalSheet");
        building.Work(player, HandsSystem.Held(HandsSystem.Active(player)), new BuildPlace(Entity.Null, default, BlockSide.Down, sheet, feet.ToDouble()), 0, 100f);
        var tube = Find(new QueryDescription().WithAll<BuildPartComponent>(), e => e.Get<BuildPartComponent>().Id == "RolledSheet");
        Report.Check("build.skill", tube != Entity.Null && ItemQuality.Of(tube) == 2 && Stock("MetalSheet") == sheets - 1,
            $"a tube of quality {ItemQuality.Of(tube)}, {Stock("MetalSheet")} of {sheets} sheets left");

        // A machine: a box, a hole with a button in it, and a mount. Then the button works.
        var machine = Entity.Null;
        string made = "";
        void On(Entity item, Vector3 at, string held)
        {
            var tool = ScenarioApp.C.PrototypeManager.SpawnFromPrototype(held);
            var place = new BuildPlace(Entity.Null, default, BlockSide.Down, item, at.ToDouble());
            made += $" {building.MoveAt(tool, place, 0)?.Id ?? "nothing"}";
            building.Work(player, tool, place, 0, 100f);
            if (tool.IsAlive()) building.DespawnEntity(tool);
        }
        Entity Part(string id) => Find(new QueryDescription().WithAll<BuildPartComponent, TransformComponent>(), e => e.Get<BuildPartComponent>().Id == id);
        var pile = ScenarioApp.C.PrototypeManager.SpawnFromPrototype("MetalRod");
        pile.Get<TransformComponent>().Position = new(30, 0, 30);
        pile.Get<BuildMaterialComponent>().Count = 12;
        On(pile, default, "WeldingTorch");
        On(Part("MachineFrame"), default, "MetalSheet");
        On(Part("LooseShell"), default, "Screwdriver");
        machine = Part("MachineShell");
        for (int i = 0; i < 5; i++) yield return null; // it gets its panel sockets
        if (machine != Entity.Null)
        {
            var t = machine.Get<TransformComponent>();
            Vector3 Front(float x, float y) => t.Position.ToFloat() + Vector3.Transform(new Vector3(x, y, 0.5f), t.Rotation);
            foreach (string held in new[] { "MetalSaw", "ButtonDoodad", "Screwdriver" }) On(machine, Front(-0.2f, 0.8f), held);
            foreach (string held in new[] { "MetalSaw", "LampDoodad", "Screwdriver" }) On(machine, Front(0.2f, 0.8f), held);
            On(machine, Front(0f, 0.3f), "BoardMount");
            for (int i = 0; i < 5; i++) yield return null;
        }
        // The board goes in as the board tools would put it there.
        float lit = 0f;
        if (machine != Entity.Null && machine.Has<BoardBayComponent>())
        {
            machine.Get<BoardComponent>() = new BoardComponent { Parts = new() { new BoardPart { Id = "go", Kind = BoardPartKind.Amplifier, In = ["button_1"], Out = "lamp_2" } } };
            ref var bay = ref machine.Get<BoardBayComponent>();
            (bay.BoardOut, bay.Mount) = (false, 0f);
            var button = Find(new QueryDescription().WithAll<MachineControlComponent>(), e => e.Get<MachineControlComponent>().Machine == machine);
            for (int i = 0; i < 40 && button != Entity.Null; i++)
            {
                (button.Get<MachineControlComponent>().Grabbed, button.Get<MachineControlComponent>().Target) = (true, 0.012f);
                yield return null;
            }
            lit = machine.Has<MachineIndicatorStateComponent>() ? machine.Get<MachineIndicatorStateComponent>().Levels.ElementAtOrDefault(1) : -1f;
        }
        Report.Check("build.machine", lit >= 1f, $"lamp at {lit:0.0}:{made}");

        var grids = new QueryDescription().WithAll<BlockGridComponent>();
        foreach (var _ in Take("MetalRod")) yield return null;
        building.Work(player, HandsSystem.Held(HandsSystem.Active(player)), new BuildPlace(Entity.Null, default, BlockSide.Down, Entity.Null, new Vector3D<double>(60, 0, 60), 0.5f), 0, 10f);
        var ship = Find(new QueryDescription().WithAll<BuiltGridComponent, BlockGridComponent>(), _ => true);
        bool begun = ship != Entity.Null && ship.Get<BlockGridComponent>().Grid.BlockCount == 1;
        for (int i = 0; i < 5; i++) yield return null;
        foreach (var _ in Take("")) yield return null;
        if (begun) building.Work(player, Entity.Null, new BuildPlace(ship, default, BlockSide.Down, Entity.Null, default), 0, 10f);
        for (int i = 0; i < 5; i++) yield return null;
        Report.Check("build.ship", begun && world.CountEntities(in grids) == 1, $"begun {begun}, {world.CountEntities(in grids)} ships left");
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Station");
        for (int i = 0; i < 30; i++) yield return null;
        var station = Find(new QueryDescription().WithAll<BlockGridComponent, AirMapComponent>(), _ => true);
        Report.Check("load", playing && station != Entity.Null, sp.LastError ?? "");
        if (!playing || station == Entity.Null) yield break;

        var blocks = Sys<BlockGridSystem>();
        var air = Sys<RoomAirSystem>();
        var view = Sys<BlockGridViewSystem>();
        var map = station.Get<AirMapComponent>().Map;
        float standard = air.Settings.StandardPressure;
        // Two rooms and the airlock, doors and windows counted in the room they hold air for.
        Report.Check("rooms", map.Rooms.Select(r => r.Volume).Order().SequenceEqual([28, 60, 76]) && map.Openings.All(o => !o.Doorway && o.B != AirMap.Outside),
            string.Join(", ", map.Rooms.Select(r => $"{r.Volume} m3 at {r.Pressure(standard):0.0} kPa")));

        int statics = view.StaticCount;
        Report.Check("view", view.ChunkCount == station.Get<BlockGridComponent>().Grid.Chunks.Count && statics is > 0 and < 100, $"{view.ChunkCount} chunks, {statics} boxes");

        Vector3 inWest = new(0, 1.5f, 1);
        bool wall = ScenarioApp.C.WorldQuery.RaycastWorld(inWest, -Vector3.UnitX, 20f, out var hit) && MathF.Abs(hit.Distance - 2f) < 0.01f && hit.Surface == station;
        Report.Check("solid", wall && air.RoomAt(inWest.ToDouble())?.Volume == 60, $"wall at {hit.Distance:0.00} m");

        foreach (var _ in Wait(2f)) yield return null;
        var player = Find(new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>(), e => e.Get<CombatMovementComponent>().PlayerControlled);
        double feet = player == Entity.Null ? double.NaN : player.Get<TransformComponent>().Position.Y;
        Report.Check("stand", Math.Abs(feet) < 0.1, $"feet at {feet:0.00} m");

        // Alt-click on the door between the rooms, from a metre in front of it: both of its blocks open, and on the next click shut.
        var clicks = Sys<AltClickSystem>();
        var doorCell = new BlockCell(6, 1, 2);
        var at = Sys<DoorSystem>().PointOf(station, doorCell).ToFloat() - Vector3.UnitX * 0.45f;
        ref var body = ref player.Get<TransformComponent>();
        var stood = body.Position;
        body.Position = (at with { Y = 0f } - Vector3.UnitX).ToDouble();
        var from = (at - Vector3.UnitX * 1.5f).ToDouble();
        var deck = station.Get<BlockGridComponent>().Grid;
        bool Both(bool state) => deck[doorCell].Open == state && deck[doorCell.Next(BlockSide.Up)].Open == state;
        string opens = clicks.Resolve(player, from, Vector3.UnitX, true);
        bool swung = Both(true);
        string shuts = clicks.Resolve(player, from, Vector3.UnitX, true);
        Report.Check("door.click", swung && Both(false), $"{opens} / {shuts}");
        player.Get<TransformComponent>().Position = (at with { Y = 0f } - Vector3.UnitX * 5f).ToDouble();
        string far = clicks.Resolve(player, from, Vector3.UnitX, true);
        Report.Check("door.far", Both(false) && far.Contains("too far"), far);
        // Just through it, with the camera still on the other side: the open door behind the player's back stays open.
        Sys<DoorSystem>().Use(station, doorCell, true);
        player.Get<TransformComponent>().Position = (at with { Y = 0f } + Vector3.UnitX * 1.5f).ToDouble();
        string behind = clicks.Resolve(player, from, Vector3.UnitX, true);
        Report.Check("door.behind", Both(true), behind);
        Sys<DoorSystem>().Use(station, doorCell, false);
        player.Get<TransformComponent>().Position = stood;

        foreach (var step in Building(player, station)) yield return step;

        bool opened = blocks.SetOpen(station, new BlockCell(16, 1, 2), true) & blocks.SetOpen(station, new BlockCell(16, 2, 2), true);
        foreach (var _ in Wait(12f)) yield return null;
        var pressures = map.Rooms.OrderBy(r => r.Volume).Select(r => r.Pressure(standard)).ToList();
        Report.Check("airlock", opened && pressures.Count == 3 && pressures[0] < 5 && pressures.Skip(1).All(p => p > 101), string.Join(", ", pressures.Select(p => $"{p:0.0} kPa")));

        // The west wall, two metres from inWest.
        var gone = new BlockCell(0, 2, 4);
        bool broke = blocks.Break(station, gone);
        yield return null;
        yield return null;
        bool through = !ScenarioApp.C.WorldQuery.RaycastWorld(inWest, -Vector3.UnitX, 20f, out _);
        Report.Check("break", broke && through && air.RoomAt(inWest.ToDouble()) is { Holed: true }, $"broke {broke}, open {through}");
        foreach (var _ in Wait(6f)) yield return null;
        double left = air.RoomAt(inWest.ToDouble())?.Pressure(standard) ?? 0;
        Report.Check("drain", left < 30, $"{left:0.0} kPa after 6 s");

        sp.Leave();
        for (int i = 0; i < 3; i++) yield return null;
        Report.Check("leave", view.ChunkCount == 0 && view.StaticCount == 0, $"{view.ChunkCount} chunks, {view.StaticCount} boxes");
    }
}
