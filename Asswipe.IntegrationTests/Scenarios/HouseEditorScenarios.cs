using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Maps;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Clicks a house of the town in Solar in the Map Editor and changes how it is built.</summary>
[Scenario("house-editor", Small = true)]
public static class HouseEditorScenarios
{
    private const string MapId = "HouseEditorScenarioTemp";

    private static IEnumerable Frames(int count)
    {
        for (int i = 0; i < count; i++) yield return null;
    }

    public static IEnumerator Run()
    {
        foreach (var _ in Frames(5)) yield return null;
        var graphics = Sys<GraphicsSettingsSystem>().Current;
        graphics.Quality = GraphicsQuality.Low;
        foreach (var effect in GraphicsSettings.Effects) effect.Set(graphics, false);
        IoCManager.Resolve<AtmospherePass>().Quality = SkyQuality.Off;

        var (ed, towns, patch, proto) = (Sys<MapEditorSystem>(), Sys<SettlementSystem>(), Sys<MapPatchSystem>(), Sys<PrototypeManager>());
        Sys<UiScreenSystem>().Show(MapEditorSystem.ScreenId);
        foreach (var _ in Frames(3)) yield return null;
        ed.LoadFile("Solar");
        foreach (var _ in Frames(20)) yield return null;
        int town = ed.Document.Entities.First(e => proto.Has<SettlementComponent>(e)).Uid;
        ed.Select(town);
        ed.Handle("map:focus");
        SettlementPlanner.Plan Plan() => towns.TryGetPlan(patch.EntityOf(town), out var plan) ? plan : new SettlementPlanner.Plan();
        for (var watch = System.Diagnostics.Stopwatch.StartNew(); watch.Elapsed.TotalSeconds < 60 && Plan().Buildings.Count == 0;) yield return null;

        var cottages = Plan().Buildings.Where(b => b.BuildingId == "VillageCottage").ToList();
        var (picked, other) = (cottages[0], cottages[1]);
        SettlementPlanner.BuildingLot At(string lot) => Plan().Buildings.First(b => b.LotKey == lot);

        ed.Handle("map:house-edit");
        bool none = !ed.Houses.Open;
        var facing = Vector3.Transform(Vector3.UnitZ, picked.Rotation);
        var eye = picked.Position + (Vector3.Transform(new Vector3(0f, 3f, 0f), picked.Rotation) + facing * 8f).ToDouble();
        bool hit = ed.Pick(eye, Vector3.Normalize(-facing - Vector3.Transform(Vector3.UnitY, picked.Rotation) * 0.1f), new Vector2(-9999f), out int uid);
        ed.Select(uid);
        ed.Handle("map:house-edit");
        foreach (var _ in Frames(3)) yield return null;
        Report.Check("pick", none && hit && uid == town && ed.Houses.Id == "VillageCottage" && ed.PropertyNames.Contains("Crookedness"), $"{ed.Houses.Id}: {ed.StatusText}");

        // One change, and every house of the design has it. The others are left alone. (A wider base takes a wider plot, so the town may fit fewer of them.)
        var (before, brick) = (towns.SpecOf(At(picked.LotKey)), towns.SpecOf(Plan().Buildings.First(b => b.BuildingId == "TownhouseBrick")));
        ed.SetProperty("Crookedness", HouseDesigns.Presets[^1].Name);
        foreach (var _ in Frames(5)) yield return null;
        bool crooked = !ReferenceEquals(before, towns.SpecOf(At(picked.LotKey))) && !proto.Index<SettlementBuildingPrototype>("VillageCottage").House.Shape.Straight;
        Report.Check("edit", crooked && ed.Unsaved && At(picked.LotKey).BuildingId == "VillageCottage"
            && ReferenceEquals(brick, towns.SpecOf(Plan().Buildings.First(b => b.BuildingId == "TownhouseBrick"))), $"crooked {crooked}, unsaved {ed.Unsaved}, {Plan().Buildings.Count(b => b.BuildingId == "VillageCottage")} of {cottages.Count} cottages");
        ed.Handle("map:undo");
        foreach (var _ in Frames(5)) yield return null;
        bool straight = proto.Index<SettlementBuildingPrototype>("VillageCottage").House.Shape.Straight;
        ed.Handle("map:redo");
        foreach (var _ in Frames(5)) yield return null;
        bool again = !proto.Index<SettlementBuildingPrototype>("VillageCottage").House.Shape.Straight;
        ed.Handle("map:undo");
        foreach (var _ in Frames(5)) yield return null;
        Report.Check("undo", straight && again && ed.Houses.Id == "VillageCottage");

        // A design of its own, with another floor: only this house changes.
        ed.Handle("map:house-own");
        foreach (var _ in Frames(5)) yield return null;
        string own = ed.Houses.Id;
        ed.SetProperty("Edit", "Floors and stairs");
        ed.Handle("map:house-add");
        foreach (var _ in Frames(5)) yield return null;
        Report.Check("own", own == "VillageCottage2" && At(picked.LotKey).BuildingId == own && At(other.LotKey).BuildingId == "VillageCottage"
            && towns.SpecOf(At(picked.LotKey)).Stairs.Length == 1 && towns.SpecOf(At(other.LotKey)).Stairs.Length == 0, $"{own}, {towns.SpecOf(At(picked.LotKey)).Stairs.Length} stairs");

        // Saved with the map, in a file of its own, and nothing else is written.
        string[] places = [MapFiles.EnsureDirectory(), MapFiles.SourceDirectory()];
        List<string> Files() => places.Select(p => Path.Combine(p, "..", "Prototypes", "Maps", "Houses", own + ".yml")).Where(File.Exists).ToList();
        bool saved = ed.Save(MapId);
        var files = Files();
        Report.Check("save", saved && files.Count > 0 && ed.StatusText.Contains("and 1 house design.") && HouseFiles.Read(File.ReadAllText(files[0])).House.Floors.Count == 2, ed.StatusText);
        foreach (string file in files) File.Delete(file);
        foreach (string dir in places) File.Delete(Path.Combine(dir, MapId + ".yml"));

        // A building from the ground up takes the place of the house, and may begin as any other one.
        ed.Handle("map:house-new");
        foreach (var _ in Frames(5)) yield return null;
        bool plain = ed.Houses.Id == "Building1" && At(picked.LotKey).BuildingId == "Building1" && towns.SpecOf(At(picked.LotKey)).Doors.Length == 1;
        ed.SetProperty("Start over as", "Clock Tower");
        foreach (var _ in Frames(5)) yield return null;
        bool tower = At(picked.LotKey).BuildingId == "Building1" && towns.SpecOf(At(picked.LotKey)).Stairs.Length == 3;
        Report.Check("new", plain && tower, $"plain {plain}, tower {tower}");
        ed.Handle("map:undo");
        ed.Handle("map:undo");
        foreach (var _ in Frames(5)) yield return null;
        Report.Check("new.undo", At(picked.LotKey).BuildingId == own && !ed.Houses.Open && proto.TryIndex<SettlementBuildingPrototype>("Building1") == null, $"{At(picked.LotKey).BuildingId}, {ed.Houses.Id}");
        ed.Handle("map:house-edit");
        foreach (var _ in Frames(3)) yield return null;
        ed.SetProperty("Edit", "Floors and stairs");

        // What wasn't saved is gone when the editor closes.
        ed.SetProperty("Height", "4");
        foreach (var _ in Frames(3)) yield return null;
        ed.Handle("map:close");
        foreach (var _ in Frames(3)) yield return null;
        ed.Handle("map:close");
        foreach (var _ in Frames(3)) yield return null;
        Report.Check("close", !ed.Houses.Open && !ed.Houses.Unsaved && proto.Index<SettlementBuildingPrototype>(own).House.Floors[0].Height != 4f, Sys<UiScreenSystem>().CurrentScreen);
    }
}
