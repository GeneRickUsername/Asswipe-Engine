using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.Admin;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Spawning;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Edits the Solar map: stamped levels, going into one, and the ghost's hands taking things out of the map and putting them back.</summary>
[Scenario("map-editor", Small = true)]
public static class MapEditorScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static IEnumerable Frames(int count)
    {
        for (int i = 0; i < count; i++) yield return null;
    }

    static List<Entity> Batteries()
    {
        var found = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<SpawnedFromComponent, TransformComponent>(), (Entity e, ref SpawnedFromComponent from) => { if (from.Prototype == "Battery") found.Add(e); });
        return found;
    }

    public static IEnumerator Run()
    {
        foreach (var _ in Frames(5)) yield return null;
        var graphics = Sys<GraphicsSettingsSystem>().Current;
        graphics.Quality = GraphicsQuality.Low;
        foreach (var effect in GraphicsSettings.Effects) effect.Set(graphics, false);
        IoCManager.Resolve<AtmospherePass>().Quality = SkyQuality.Off;

        var (ed, menu, patch, stamps, ghosts) = (Sys<MapEditorSystem>(), Sys<SpawnMenuSystem>(), Sys<MapPatchSystem>(), Sys<LevelStampSystem>(), Sys<EditorGhostSystem>());
        var proto = Sys<PrototypeManager>();
        Sys<UiScreenSystem>().Show(MapEditorSystem.ScreenId);
        foreach (var _ in Frames(3)) yield return null;
        bool loaded = ed.LoadFile("Solar");
        foreach (var _ in Frames(40)) yield return null;
        var ghost = AdminGhostSystem.FindGhost(ScenarioApp.C.World);
        Report.Check("open", loaded && ghost != Entity.Null && (ghost.Get<TransformComponent>().Position - ed.View.Camera.Get<TransformComponent>().Position).Length < 0.01, ed.StatusText);
        var arena = ed.Document.Entities.First(e => proto.Has<LevelStampComponent>(e) && proto.Get<LevelStampComponent>(e).Level == "Arena");
        // On the 60 km Home planet, focus Arena and let the globe flight arrive so LevelStampSystem wakes it.
        ed.Select(arena.Uid);
        ed.Handle("map:focus");
        for (float t = 0; t < 5f && !patch.EntityOf(arena.Uid).Get<LevelStampStateComponent>().Loaded; t += ScenarioApp.LastDelta) yield return null;
        foreach (var _ in Frames(5)) yield return null;
        Report.Check("stamps.load", patch.EntityOf(arena.Uid).Get<LevelStampStateComponent>().Loaded, string.Join(", ", stamps.All().Select(s => $"{s.Get<LevelStampComponent>().Level} {s.Get<LevelStampStateComponent>().Loaded}")));

        // An edit leaves everything else alone, the ghost too.
        int loads = patch.Loads;
        var planet = Sys<SolarBodySystem>().PlanetOf("Home");
        ed.Handle("map:add-wall");
        foreach (var _ in Frames(2)) yield return null;
        int wall = ed.SelectedUid;
        var was = patch.EntityOf(wall);
        ed.SetProperty("Size X", (8 + ed.Grid).ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var _ in Frames(2)) yield return null;
        var became = patch.EntityOf(wall);
        Report.Check("patch", patch.Loads == loads && was != became && !was.IsAlive() && became.Get<MapBrushComponent>().Size.X == 8 + ed.Grid && planet.IsAlive() && ghost.IsAlive(), $"{patch.Loads - loads} loads");

        // A stamp is one object: turned, moved over the ground, and put down by the menu.
        ed.Select(arena.Uid);
        var before = proto.Get<LevelStampComponent>(arena);
        ed.SetPosition(arena.Uid, ed.PositionOf(arena.Uid) + new Vector3(10, 0, 0));
        var after = proto.Get<LevelStampComponent>(arena);
        foreach (var _ in Frames(3)) yield return null;
        // 10 m on a ball of planet.Radius at before.Latitude (with slight grade/elevation change on a sloped hillside).
        double planetR = planet.Get<Asswipe.Shared.Components.Planet.PlanetComponent>().Radius;
        double degrees = 10.0 / (planetR * Math.Cos(before.Latitude * Math.PI / 180.0)) * 180.0 / Math.PI;
        double movedDeg = Math.Sqrt(Math.Pow((after.Longitude - before.Longitude) * Math.Cos(before.Latitude * Math.PI / 180.0), 2) + Math.Pow(after.Latitude - before.Latitude, 2));
        double wantDeg = 10.0 / planetR * 180.0 / Math.PI;
        Report.Check("stamp.move", ed.SelectedKind == MapObjectKind.Stamp && Math.Abs(movedDeg - wantDeg) < Math.Max(0.004, degrees * 0.25) && patch.Loads == loads
            && patch.EntityOf(arena.Uid).Get<LevelStampStateComponent>().Loaded, $"from {before.Latitude} {before.Longitude} {before.Height} to {after.Latitude} {after.Longitude} {after.Height} (moved {movedDeg:0.0000} deg, want {wantDeg:0.0000})");
        // Dragged with the gizmo it goes along step by step, before the level itself follows. (Turned, it may lie on other bumps of the ground.)
        ed.TryGizmoTarget(out var from, out var turn, out var size);
        for (int i = 1; i <= 4; i++) ed.ApplyGizmo(from - new Vector3(2.5f * i, 0, 0), turn, size);
        ed.ApplyGizmo(ed.PositionOf(arena.Uid), Quaternion.Normalize(turn * Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f)), size);
        var back = proto.Get<LevelStampComponent>(arena);
        Report.Check("stamp.drag", Math.Abs(back.Longitude - before.Longitude) < 0.01 && (ed.PositionOf(arena.Uid) - from + new Vector3(10, 0, 0)).Length() < 1.5f && Math.Abs(back.Heading - before.Heading + 0.5 * 180 / Math.PI) < 0.5, $"off by {ed.PositionOf(arena.Uid) - from + new Vector3(10, 0, 0)}, back at {back.Latitude} {back.Longitude} {back.Height}, heading {back.Heading} (from {before.Heading})");
        after = back;
        int count = stamps.All().Count;
        bool put = menu.Target.Stamp(new LevelStampComponent { Level = "Dock", On = "" }, new TransformComponent { Position = new Vector3D<double>(0, 30, -30), Rotation = Quaternion.Identity }, Entity.Null, out string said);
        foreach (var _ in Frames(3)) yield return null;
        int dock = ed.SelectedUid;
        Report.Check("stamp.put", put && stamps.All().Count == count + 1 && ed.Document.Find(dock)?.Proto == "LevelStamp" && patch.EntityOf(dock) != Entity.Null, said);
        ed.Handle("map:delete");
        foreach (var _ in Frames(3)) yield return null;
        Report.Check("stamp.delete", stamps.All().Count == count && ed.Document.Find(dock) == null);

        // Into the level and out again.
        ed.Select(arena.Uid);
        ed.Handle("map:into");
        foreach (var _ in Frames(5)) yield return null;
        bool inside = ed.MapId == "Arena" && ed.Document.Find(arena.Uid) != arena && ghost.IsAlive();
        ed.Handle("map:out");
        foreach (var _ in Frames(5)) yield return null;
        Report.Check("into", inside && ed.MapId == "Solar" && ed.SelectedUid == arena.Uid && ed.Unsaved && proto.Get<LevelStampComponent>(ed.Document.Find(ed.SelectedUid)!).Longitude == after.Longitude, ed.StatusText);

        // As far out as the suns.
        ed.Handle("map:view-system");
        foreach (var _ in Frames(2)) yield return null;
        float far = ed.View.Distance;
        int lines = ed.OverlayPen.LineCount;
        ed.Handle("map:view-level");
        Report.Check("system", far > 100_000f && lines > 50, $"{far / 1000f:0} km out, {lines} lines");

        // The hands take a battery out of the map, and put it back under its uid.
        menu.Target.Put("Battery", new SpawnSpot(new Vector3D<double>(4, 0.1, 4), Quaternion.Identity), out _);
        foreach (var _ in Frames(3)) yield return null;
        int battery = ed.SelectedUid;
        var at = patch.EntityOf(battery).Get<TransformComponent>().Position;
        var eye = at + new Vector3D<double>(0, 5, 0.5);
        Vector3 Toward(Vector3D<double> point) => Vector3.Normalize((point - eye).ToFloat());
        Report.Check("hands.off", !ghosts.Click(eye, Toward(at)) && ghosts.Carried == 0);
        ed.Handle("map:hands");
        bool reached = ghosts.Click(eye, Toward(at));
        foreach (var _ in Frames(40)) yield return null;
        bool taken = ghosts.Carried == 1 && ed.Document.Find(battery) == null;
        const string id = "MapEditorScenarioTemp";
        bool saved = ed.Save(id);
        bool left = MapSerializer.TryLoad(MapFiles.Resolve(id)!, out var written, out _) && written.Entities.All(e => e.Proto != "Battery");
        Report.Check("hands.take", reached && taken && saved && left && ed.StatusText.Contains("1 thing in your hands or bag was left out"), $"reached {reached}, {ghosts.Carried} carried, {ed.StatusText}");
        // All of it loaded again: the ghost keeps what it holds.
        ed.Select(ed.Document.Settings!.Uid);
        proto.Edit(ed.Document.Settings!, (ref MapInfoComponent m) => m.Name = "Changed");
        loads = patch.Loads;
        ed.SetProperty("nothing", "0");
        ed.SetPosition(wall, ed.PositionOf(wall));
        foreach (var _ in Frames(5)) yield return null;
        Report.Check("reload", patch.Loads == loads + 1 && ghost.IsAlive() && ghosts.Carried == 1, $"{patch.Loads - loads} loads, {ghosts.Carried} carried");

        // Place the battery on the loaded planet surface near the ghost so raycasting downward hits actual ground.
        planet = Sys<SolarBodySystem>().PlanetOf("Home");
        var homeComp = planet.Get<Asswipe.Shared.Components.Planet.PlanetComponent>();
        var homeShape = Sys<Asswipe.Shared.Systems.Ground.GroundSystem>().Of(homeComp);
        var homeFrame = Asswipe.Shared.Systems.Ground.GroundSystem.FrameOf(planet.Get<TransformComponent>());
        var putWay = Vector3D.Normalize(homeFrame.In(new Vector3D<double>(-4, 0, 4)));
        var there = homeFrame.Out(putWay * (homeShape.Radius + homeShape.Underfoot(putWay)));
        var putUp = homeFrame.OutWay(putWay);
        eye = there + putUp * 5.0 + new Vector3D<double>(0, 0, 0.5);
        ghosts.Click(eye, Toward(there));
        foreach (var _ in Frames(90)) yield return null;
        var entry = ed.Document.Find(battery);
        int near = Batteries().Count(b => (b.Get<TransformComponent>().Position - there).Length < 2.0 || (b.Get<TransformComponent>().Position - at).Length < 1.0);
        var lies = entry == null ? default : ed.PositionOf(battery);
        Report.Check("hands.put", ghosts.Carried == 0 && entry?.Proto == "Battery" && (lies - there.ToFloat()).Length() < 2f && near == 1,
            $"{ghosts.Carried} carried, in the map {entry != null} at {lies} (want {there}), {near} in the world");

        foreach (string dir in new[] { MapFiles.EnsureDirectory(), MapFiles.SourceDirectory() }) File.Delete(Path.Combine(dir, id + ".yml"));
        ed.Handle("map:close");
        foreach (var _ in Frames(3)) yield return null;
        Report.Check("close", Sys<UiScreenSystem>().CurrentScreen == "EditorSelector" && !ghost.IsAlive() && stamps.All().Count == 0);
    }
}
