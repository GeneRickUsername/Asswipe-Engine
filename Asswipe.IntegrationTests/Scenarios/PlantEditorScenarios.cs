using System.Collections;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.Ground;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Nature;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Nature;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Changes plants in the Plant Editor, saves one under another name and puts that down.</summary>
[Scenario("plant-editor", Small = true, Renders = true)]
public static class PlantEditorScenarios
{
    private const string Made = "ScenarioPlant";

    private static IEnumerable Frames(int count)
    {
        for (int i = 0; i < count; i++) yield return null;
    }

    public static IEnumerator Run()
    {
        string[] files = [.. new[] { PoseAuthoring.ResolveSourcePrototypesDirectory(), Path.Combine("Assets", "Prototypes") }.Select(d => Path.Combine(d, PlantFiles.Folder, Made + ".yml"))];
        void Cleanup() { foreach (string file in files) { try { File.Delete(file); } catch { } } }
        Cleanup();
        EventHandler onExit = (_, _) => Cleanup();
        AppDomain.CurrentDomain.ProcessExit += onExit;
        foreach (var _ in Frames(5)) yield return null;
        var (ed, proto) = (Sys<PlantEditorSystem>(), Sys<PrototypeManager>());
        Sys<UiScreenSystem>().Show(PlantEditorSystem.ScreenId);
        foreach (var _ in Frames(4)) yield return null;

        var plants = proto.EnumeratePrototypes<PlantDesignPrototype>().ToList();
        Report.Check("starters", Enum.GetValues<PlantKind>().All(k => plants.Any(p => p.Kind == k && p.Starter))
            && plants.All(p => proto.TryIndex<FoliageSpeciesPrototype>(p.ID)?.Plant == p.ID && proto.HasEntityPrototype(p.ID)), string.Join(", ", plants.Select(p => p.ID)));
        var made = new List<string>();
        foreach (var kind in Enum.GetValues<PlantKind>())
        {
            ed.Handle($"plt:new:{kind}");
            foreach (var _ in Frames(2)) yield return null;
            if (ed.Design?.Kind == kind && ed.Grown is { Triangles: > 100 } && !ed.Changed) made.Add($"{kind} {ed.Grown.Triangles}");
        }
        Report.Check("new", made.Count == Enum.GetValues<PlantKind>().Length, string.Join(", ", made));

        ed.Load("JunglePalm");
        foreach (var _ in Frames(2)) yield return null;
        float high = ed.Grown!.Bounds().High.Y;
        var moved = new WidgetSliderEvent(default, "plt:slide:height", 12f, true);
        EventBus.Send(ref moved);
        foreach (var _ in Frames(14)) yield return null;
        float higher = ed.Grown!.Bounds().High.Y;
        Report.Check("slider", ed.Design!.Height == 12f && higher > high + 3f && ed.Changed, $"{high} to {higher} m, changed {ed.Changed}");

        ed.Edits.Undo();
        foreach (var _ in Frames(2)) yield return null;
        Report.Check("undo", MathF.Abs(ed.Grown!.Bounds().High.Y - high) < 1e-3f, $"{ed.Grown.Bounds().High.Y} m");
        ed.Slide("height", 12f);
        foreach (var _ in Frames(2)) yield return null;

        var before = ed.Grown.Stems.Vertices[^1];
        ed.Handle("plt:seed");
        foreach (var _ in Frames(2)) yield return null;
        Report.Check("seed", ed.Grown!.Stems.Vertices[^1] != before, $"{ed.Design.Seed}");

        // Hue of the leaves to red.
        moved = new WidgetSliderEvent(default, "plt:color:0", 0f, true);
        EventBus.Send(ref moved);
        foreach (var _ in Frames(2)) yield return null;
        Report.Check("color", ed.Design.LeafColor.X > ed.Design.LeafColor.Y * 2f, $"{ed.Design.LeafColor}");

        int painted = ed.Grown!.Leaves.Vertices.Count;
        ed.Design.Leaf = "Heart";
        ed.Slide("leaves", 9f);
        foreach (var _ in Frames(2)) yield return null;
        Report.Check("own-leaf", ed.Grown!.LeafCount >= 9 && ed.Grown.Leaves.Vertices.Count > ed.Grown.LeafCount * 50, $"{ed.Grown.Leaves.Vertices.Count} corners for {ed.Grown.LeafCount} leaves, {painted} before");

        try
        {
            bool taken = ed.Save("JungleTree");
            Report.Check("save.taken", !taken && ed.StatusText.Contains("already"), ed.StatusText);
            bool saved = ed.Save(Made);
            var species = proto.TryIndex<FoliageSpeciesPrototype>(Made);
            Report.Check("save", saved && !ed.Changed && files.All(File.Exists) && species?.Plant == Made && MathF.Abs(species.ColliderRadius - ed.Design!.StemRadius) < 1e-4f && proto.TryIndex<PlantDesignPrototype>("JunglePalm")!.Height < 12f, ed.StatusText);

            var (solids, foliage) = (Sys<PlantSolidSystem>(), Sys<FoliageRenderSystem>());
            int solid = solids.Count;
            var plant = proto.SpawnFromPrototype(Made);
            ref var place = ref plant.Get<TransformComponent>();
            (place.Position, place.Rotation, place.Scale) = (ed.View.Origin + new Vector3D<double>(3, 0, 0), Quaternion.Identity, Vector3.One);
            place.WorldMatrix = place.LocalMatrix;
            foreach (var _ in Frames(3)) yield return null;
            Report.Check("solid", solids.Count == solid + 1, $"{solids.Count}");
            Report.Check("drawn", foliage.LastDrawn.Contains(Made), string.Join(", ", foliage.LastDrawn));
            foliage.DespawnEntity(plant);
            foreach (var _ in Frames(3)) yield return null;
            Report.Check("solid.gone", solids.Count == solid, $"{solids.Count}");
        }
        finally
        {
            AppDomain.CurrentDomain.ProcessExit -= onExit;
            Cleanup();
        }

        // Every biome has plants of its own, and every plant that comes with the game grows somewhere.
        var biomes = proto.EnumeratePrototypes<BiomePrototype>().ToList();
        var grown = biomes.SelectMany(b => b.Foliage).Select(f => f.Species).ToHashSet();
        string[] lost = [.. plants.Where(p => !grown.Contains(p.ID)).Select(p => p.ID), .. grown.Where(s => proto.TryIndex<FoliageSpeciesPrototype>(s) == null),
            .. biomes.Where(b => b.Foliage.Count(f => plants.Any(p => p.ID == f.Species)) < 2).Select(b => b.ID)];
        Report.Check("biome", biomes.Count >= 10 && lost.Length == 0, lost.Length == 0 ? $"{biomes.Count} biomes" : string.Join(", ", lost));
    }
}
