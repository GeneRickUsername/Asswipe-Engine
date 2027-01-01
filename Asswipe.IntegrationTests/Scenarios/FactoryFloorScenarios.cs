using System.Collections;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Craft;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Maps;
using Asswipe.Shared.YAML;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Builds a craft in the Factory Floor the way KSP does it, saves it, loads it and launches it. Every check prints a RESULT line.</summary>
[Scenario("factory-floor", Small = true)]
public static class FactoryFloorScenarios
{
    private const string Made = "ScenarioCraft";
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    private static void DeleteMade()
    {
        foreach (string dir in new[] { CraftFiles.EnsureDirectory(), CraftFiles.SourceDirectory() })
            File.Delete(Path.Combine(dir, Made + ".yml"));
    }

    public static IEnumerator Run()
    {
        DeleteMade();
        for (int i = 0; i < 5; i++) yield return null;
        var screens = Sys<UiScreenSystem>();
        screens.Show(FactoryFloorSystem.ScreenId);
        for (int i = 0; i < 5; i++) yield return null;
        var bay = Sys<FactoryFloorSystem>();
        string Tree() => $"root {bay.Root}: " + string.Join(", ", bay.Parts.Select(p => $"{p.Id}<{p.Parent} {p.Proto} {p.Position:0.00}{(p.Attached ? "" : " loose")}"));
        FactoryFloorSystem.PartView Part(string proto) => bay.Parts.First(p => p.Proto == proto);
        var down = -Vector3.UnitY;

        // Everything fits on a 1280 x 720 window (this one is smaller: the panel on the right hangs off its edge).
        var find = Sys<PrototypeManager>();
        Vector2 End(string name) { var r = find.FindWidget(screens.CurrentRoot, name).Get<WidgetRectComponent>(); return r.ComputedPosition + r.ComputedSize; }
        bool fits = new[] { "Panel", "TopBar", "PartPalette" }.All(n => End(n).Y <= 720f);
        Report.Check("screen.fits", fits && End("TopBar").X <= 960f, $"{End("Panel")} {End("TopBar")} {End("PartPalette")}");

        // A value that was typed in counts when the user clicks away.
        var interaction = Sys<WidgetInteractionSystem>();
        var name = find.FindWidget(screens.CurrentRoot, "CraftNameInput");
        interaction.Focus(name);
        for (int i = 0; i < 3; i++) yield return null;
        name.Get<WidgetTextComponent>().Text = "Typed!Name";
        interaction.Focus(Arch.Core.Entity.Null);
        for (int i = 0; i < 3; i++) yield return null;
        Report.Check("typed", name.Get<WidgetTextComponent>().Text == "TypedName", name.Get<WidgetTextComponent>().Text);

        // The first part is the root, once, whatever symmetry is on.
        bay.HandleAction("factory:symmetry");
        bay.Hold("CraftHullPlaneSmooth");
        bay.PlaceAlong(new Vector3(0, 20, 0), down);
        Report.Check("root", bay.Parts.Count == 1 && bay.Root == bay.Parts[0].Id && !bay.Holding, Tree());

        // Two wings on the sides, and an engine under each: the copies hang on the copies.
        var hull = bay.Parts[0].Position;
        bay.HandleAction("factory:node-snap"); // onto the side, not a node
        bay.Hold("PlaneWingMain");
        bay.PlaceAlong(hull + new Vector3(0.45f, 20, 0.3f), down);
        var wings = bay.Parts.Where(p => p.Proto == "PlaneWingMain").ToList();
        Report.Check("mirror", wings.Count == 2 && wings.All(w => w.Parent == bay.Root) && MathF.Abs(wings[0].Position.X + wings[1].Position.X) < 0.01f, Tree());
        if (wings.Count != 2) yield break;
        bay.Hold("PlaneJetEngine");
        bay.PlaceAlong(wings[0].Position + new Vector3(0.9f, 20, 0), down);
        var engines = bay.Parts.Where(p => p.Proto == "PlaneJetEngine").ToList();
        Report.Check("mirror.children", engines.Count == 2 && engines.Select(e => e.Parent).ToHashSet().SetEquals(wings.Select(w => w.Id)), Tree());

        // Picking a wing up takes its engine, and putting it back changes nothing.
        string before = Tree();
        bay.HandleAction("factory:tool:place");
        bay.ClickPart(wings[0].Id);
        int left = bay.Parts.Count;
        bay.PutHeldBack();
        Report.Check("putback", left == 1 && !bay.Holding && Tree() == before, $"{left} left, {Tree()} instead of {before}");

        // Moved somewhere else, both sides come with everything on them.
        bay.ClickPart(wings[0].Id);
        bay.PlaceAlong(hull + new Vector3(0.45f, 20, -1.2f), down);
        wings = bay.Parts.Where(p => p.Proto == "PlaneWingMain").ToList();
        engines = bay.Parts.Where(p => p.Proto == "PlaneJetEngine").ToList();
        Report.Check("move.branch", wings.Count == 2 && engines.Count == 2 && bay.Parts.All(p => p.Attached)
            && engines.Select(e => e.Parent).ToHashSet().SetEquals(wings.Select(w => w.Id)) && MathF.Abs(engines[0].Position.X + engines[1].Position.X) < 0.01f, Tree());

        // Undo and redo go through all of it.
        string moved = Tree();
        bay.HandleAction("factory:undo");
        bool undone = Tree() == before;
        bay.HandleAction("factory:redo");
        Report.Check("undo", undone && Tree() == moved, Tree());
        bay.Select(bay.Root);
        bay.HandleAction("factory:part-delete");
        int gone = bay.Parts.Count;
        bay.HandleAction("factory:undo");
        Report.Check("undo.delete", gone == 0 && Tree() == moved, $"{gone} left, {Tree()}");

        // A part put on the floor is not in the craft.
        bay.Hold("PilotChair");
        bay.PlaceAlong(new Vector3(9, 20, 9), down);
        bool loose = !Part("PilotChair").Attached;
        bay.Rename(Made);
        bay.HandleAction("factory:save-craft");
        var file = CraftFiles.Resolve(Made);
        Report.Check("loose", loose && file != null && !File.ReadAllText(file).Contains("PilotChair"), bay.Status);
        bay.ClickPart(Part("PilotChair").Id);
        bay.PlaceAlong(hull + new Vector3(0, 20, 1.5f), down);
        Report.Check("attach.loose", Part("PilotChair").Attached && bay.Unsaved, Tree());

        // Leaving with unsaved work is asked about once.
        bool left1 = screens.Leave("EditorSelector");
        for (int i = 0; i < 3; i++) yield return null;
        Report.Check("leave.asks", !left1 && screens.CurrentScreen == FactoryFloorSystem.ScreenId, bay.Status);

        // The tree is saved with it.
        bay.HandleAction("factory:save-craft");
        string saved = Tree();
        bay.HandleAction("factory:new-craft");
        bool empty = bay.Parts.Count == 0;
        bay.Load(Made);
        Report.Check("save.tree", empty && bay.Parts.Count == 6 && Tree() == saved && !bay.Unsaved, $"{Tree()} instead of {saved}");

        // The Root tool turns the tree round.
        int wing = Part("PlaneWingMain").Id, old = bay.Root;
        bay.HandleAction("factory:tool:root");
        bay.ClickPart(wing);
        Report.Check("reroot", bay.Root == wing && bay.Parts.First(p => p.Id == old).Parent == wing && bay.Parts.All(p => p.Attached), Tree());

        // A craft from before the tree was saved: one part goes, the others stay. What isn't a part stays in the file.
        bay.Load("Dock");
        int parts = bay.Parts.Count;
        var tower = Part("CraftHullPlaneHard");
        bay.Select(tower.Id);
        bay.HandleAction("factory:part-delete");
        Report.Check("old.delete", parts > 2 && bay.Parts.All(p => p.Attached) && bay.Parts.Count is > 0 && bay.Parts.Count < parts && bay.Parts.Any(p => p.Id == bay.Root), $"{parts} parts, then {Tree()}");
        bay.HandleAction("factory:undo");
        bay.Rename(Made);
        bay.HandleAction("factory:save-craft");
        var dock = MapSerializer.Load(CraftFiles.Resolve("Dock")!);
        var copy = MapSerializer.Load(CraftFiles.Resolve(Made)!);
        Report.Check("old.kept", dock.Entities.All(e => copy.Find(e.Uid)?.Proto == e.Proto)
            && dock.Entities.Where(e => e.Proto == "MapBrush").All(e => find.Get<MapBrushComponent>(copy.Find(e.Uid)!).Size == find.Get<MapBrushComponent>(e).Size),
            string.Join(", ", dock.Entities.Where(e => copy.Find(e.Uid)?.Proto != e.Proto).Select(e => $"{e.Uid} {e.Proto}")));

        // Launch: the Plane stands outside with the player in its seat.
        bay.Load("Plane");
        bay.Rename(Made);
        bay.HandleAction("factory:rollout");
        var launch = Sys<CraftLaunchSystem>();
        for (int i = 0; i < 900 && launch.Busy; i++) yield return null;
        for (int i = 0; i < 5; i++) yield return null;
        var player = Sys<SinglePlayerSystem>().PlayerEntity;
        Report.Check("launch", launch.Launched.IsAlive() && screens.CurrentScreen.Length == 0, launch.LastError);
        Report.Check("launch.seat", player.IsAlive() && player.Has<SeatedComponent>());
        DeleteMade();
    }
}
