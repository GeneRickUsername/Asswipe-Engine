using System.Collections;
using Arch.Core;
using Asswipe.Engine;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Maps;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Loads the Arena and works on a map in the Map Editor. Every check prints a RESULT line.</summary>
[Scenario("maps")]
public static class MapScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static List<MapEntityComponent> MapEntities()
    {
        var found = new List<MapEntityComponent>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<MapEntityComponent>(), (Entity e) => found.Add(e.Get<MapEntityComponent>()));
        return found;
    }

    static List<Entity> StarSkies()
    {
        var found = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<StarSkyComponent>(), (Entity e) => found.Add(e));
        return found;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        // The stars are there before any map is.
        var first = StarSkies();
        var space = Sys<AtmospherePass>();
        bool menu = first.Count == 1 && space.Space is { OnlyStars: true };
        bool playing = sp.Play("Arena");
        Report.Check("load", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 30; i++) yield return null;
        bool during = StarSkies().Count == 1 && space.Space is { OnlyStars: true };
        float pull = Sys<GravitySystem>().At(sp.PlayerEntity.Get<TransformComponent>().Position).Length();
        Report.Check("gravity.none", pull == 0f, $"{pull} g");

        var doc = Sys<MapSystem>().Current!;
        var uids = MapEntities().Where(m => m.Uid != 0).Select(m => m.Uid).Order().ToList();
        Report.Check("load.uids", uids.SequenceEqual(doc.Entities.Select(e => e.Uid).Order()), $"{uids.Count} of {doc.Entities.Count}");

        bool lane = false, brush = false;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<LaneTrackComponent>(), (Entity e) => { var l = e.Get<LaneTrackComponent>(); lane |= l.LaneCount == 3 && l.EndMin == LaneEndMode.Arena && l.PullSpeed > 0; });
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<MapBrushComponent, TransformComponent>(), (Entity e) => { var b = e.Get<MapBrushComponent>(); brush |= b.Size.X == 44f && b.Collide && e.Get<TransformComponent>().Position.Y == -0.25; });
        Report.Check("load.overrides", lane && brush, $"lane {lane}, brush {brush}");

        // Enemy spawn points placed their characters (uid 0), beside the player.
        int foes = doc.Entities.Count(e => e.Proto == "EnemySpawn");
        int characters = MapEntities().Count(m => m.Uid == 0);
        Report.Check("init.foes", characters == foes + 1, $"{characters} characters for {foes} enemy spawns and the player");
        // Playing it again starts over: what was dropped there is gone, and there is as much as the first time.
        int mapped = MapEntities().Count;
        // The spawn menu and the console, with things that have parts of their own.
        List<Entity> Placed()
        {
            var all = new List<Entity>();
            ScenarioApp.C.World.Query(new QueryDescription().WithAll<TransformComponent>(), (Entity e) => all.Add(e));
            return all;
        }
        void Put()
        {
            foreach (var id in (string[])["Light", "GravityConsole", "Battery"]) Sys<SpawnMenuSystem>().Put(id, new Vector3D<double>(5, 1, 0));
            Sys<DevConsoleSystem>().Execute("spawn Light 0 3 0");
        }
        var known = Placed();
        Put();
        ScenarioApp.C.PrototypeManager.SpawnFromPrototype("Battery");
        for (int i = 0; i < 5; i++) yield return null;
        var dropped = Placed().Except(known).ToList();
        sp.Play("Arena");
        for (int i = 0; i < 30; i++) yield return null;
        Report.Check("reload", dropped.Count >= 5 && dropped.All(e => !e.IsAlive()) && MapEntities().Count == mapped && StarSkies().Count == 1, $"{MapEntities().Count} things, {mapped} before; {dropped.Count(e => e.IsAlive())} of {dropped.Count} things put there are left");
        known = Placed();
        Put();
        for (int i = 0; i < 5; i++) yield return null;
        dropped = Placed().Except(known).ToList();
        var old = StarSkies();
        sp.Leave();
        var after = StarSkies();
        for (int i = 0; i < 3; i++) yield return null;
        // Parts go a frame after what they belong to.
        Report.Check("leave", dropped.Count >= 4 && dropped.All(e => !e.IsAlive()), $"{dropped.Count(e => e.IsAlive())} of {dropped.Count} things put there are left");
        Report.Check("stars", menu && during && MapEntities().Count == 0 && after.Count == 1 && !old.Contains(after[0]) && space.Space is { OnlyStars: true },
            $"at the menu {menu}, on the map {during}, {after.Count} after it with {MapEntities().Count} things of the map left");

        bool shown = Sys<UiScreenSystem>().Show(MapEditorSystem.ScreenId);
        Report.Check("editor", shown);
        if (!shown) yield break;
        for (int i = 0; i < 30; i++) yield return null;

        var ed = Sys<MapEditorSystem>();
        var proto = Sys<PrototypeManager>();
        ed.LoadFile("Arena");
        for (int i = 0; i < 10; i++) yield return null;
        Report.Check("init.editor-none", MapEntities().Count > 0 && MapEntities().All(m => m.Uid != 0), $"{MapEntities().Count(m => m.Uid == 0)} characters in the editor");

        ed.NewMap();
        int before = ed.Document.Entities.Count;
        ed.Handle("map:add-enemy");
        int enemy = ed.SelectedUid;
        ed.Handle("map:add-wall");
        int wall = ed.SelectedUid;
        Report.Check("editor.add", ed.Document.Entities.Count == before + 2 && ed.SelectedKind == MapObjectKind.Brush && wall == enemy + 1);

        var entry = ed.Document.Find(wall)!;
        bool stepped = ed.SetProperty("Size X", (8 + ed.Grid).ToString(System.Globalization.CultureInfo.InvariantCulture)) && ed.SetProperty("Collide", "no");
        var edited = proto.Get<MapBrushComponent>(entry);
        Report.Check("editor.edit", stepped && edited.Size.X == 8f + ed.Grid && !edited.Collide && entry.GetOverride("MapBrush", "collide") as string == "false"
                                    && entry.GetOverride("MapBrush", "visible") == null, $"size {edited.Size}, collide {edited.Collide}");

        // Back to the prototype's value: the override goes away.
        ed.SetProperty("Collide", "yes");
        Report.Check("editor.revert", entry.GetOverride("MapBrush", "collide") == null && proto.Get<MapBrushComponent>(entry).Collide);

        const string id = "MapScenarioTemp";
        bool saved = ed.Save(id);
        Report.Check("save", saved, ed.StatusText);
        if (!saved) yield break;
        var expected = ed.Document.Entities.Select(e => e.Uid).Order().ToList();
        int next = ed.Document.NextUid;
        var reloaded = ed.LoadFile(id);
        Report.Check("save.uids", reloaded && ed.Document.Entities.Select(e => e.Uid).Order().SequenceEqual(expected)
                                  && ed.Document.Find(wall) is { } w && proto.Get<MapBrushComponent>(w).Size.X == edited.Size.X);
        ed.Select(wall);
        ed.Handle("map:delete");
        ed.Handle("map:add-floor");
        Report.Check("save.no-reuse", ed.SelectedUid == next && ed.SelectedUid > wall, $"new uid {ed.SelectedUid}, expected {next}");

        foreach (string dir in new[] { MapFiles.EnsureDirectory(), MapFiles.SourceDirectory() })
            File.Delete(Path.Combine(dir, id + ".yml"));
    }
}
