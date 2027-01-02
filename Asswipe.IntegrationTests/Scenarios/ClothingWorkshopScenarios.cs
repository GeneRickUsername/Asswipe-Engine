using System.Collections;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.Clothing;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Clothing;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Physics;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Makes clothes in the Clothing Workshop as a person would, saves them, and loads them again.</summary>
[Scenario("clothing-workshop", Small = true)]
public static class ClothingWorkshopScenarios
{
    private const string Pants = "WorkshopTestPants", Flared = "WorkshopTestFlared", Coif = "WorkshopTestCoif", Plate = "WorkshopTestPlate";

    private static IEnumerable Frames(int count)
    {
        for (int i = 0; i < count; i++) yield return null;
    }

    private static IEnumerable<string> Files() => new[] { PoseAuthoring.ResolveSourcePrototypesDirectory(), Path.Combine("Assets", "Prototypes") }
        .Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "WorkshopTest*.yml", SearchOption.AllDirectories)).Distinct();

    public static IEnumerator Run()
    {
        foreach (var _ in Frames(5)) yield return null;
        var graphics = Sys<GraphicsSettingsSystem>().Current;
        graphics.Quality = GraphicsQuality.Low;
        foreach (var effect in GraphicsSettings.Effects) effect.Set(graphics, false);
        foreach (string file in Files().ToList()) File.Delete(file);
        try
        {
            foreach (var step in Steps()) yield return step;
        }
        finally
        {
            foreach (string file in Files().ToList()) File.Delete(file);
        }
    }

    private static IEnumerable Steps()
    {
        var (shop, clothes, damage, proto) = (Sys<ClothingWorkshopSystem>(), Sys<ClothingSystem>(), Sys<DamageSystem>(), Sys<PrototypeManager>());
        Sys<UiScreenSystem>().Show(ClothingWorkshopSystem.ScreenId);
        foreach (var _ in Frames(10)) yield return null;
        int Shown() => clothes.VisualsOf(shop.Worn).Count(v => v.Has<RenderMeshComponent>() && v.Get<RenderMeshComponent>().MeshId != 0);
        uint Mesh() => clothes.VisualsOf(shop.Worn)[0].Get<RenderMeshComponent>().MeshId;

        // Pants out of nothing but numbers.
        shop.Start(SoftKind.Pants);
        foreach (var _ in Frames(5)) yield return null;
        uint first = Shown() == 1 ? Mesh() : 0;
        Report.Check("pants", shop.Ready && first != 0 && shop.Soft is { Kind: SoftKind.Pants } && shop.Draft.Piece.Socket == "Legs", $"{Shown()} shown, {shop.StatusText}");
        shop.Soft!.Leg = 0.9f;
        shop.Touch();
        foreach (var _ in Frames(5)) yield return null;
        bool saved = shop.Save(Pants);
        Report.Check("longer", Shown() == 1 && Mesh() != first && saved && ClothingDraft.Read(Pants, proto)?.Soft["Pants"].Leg == 0.9f, shop.StatusText);

        // A variant with flared legs says only that, and the rest follows the pants.
        shop.Handle("cloth:variant");
        shop.Soft!.Flare = 0.15f;
        shop.Touch();
        saved = shop.Save(Flared);
        string text = Files().Where(f => f.Contains(Flared)).Select(File.ReadAllText).FirstOrDefault() ?? "";
        Report.Check("variant", saved && text.Contains($"parent: {Pants}") && text.Contains("flare: 0.15") && !text.Contains("leg:") && !text.Contains("loose"), text.Replace("\n", " | "));
        shop.Load(Pants);
        shop.Soft!.Leg = 0.5f;
        shop.Touch();
        saved = shop.Save(Pants);
        shop.Load(Flared);
        foreach (var _ in Frames(5)) yield return null;
        Report.Check("follows", saved && shop.Draft.Parent == Pants && shop.Soft is { Leg: 0.5f, Flare: 0.15f } && Shown() == 1, $"leg {shop.Soft?.Leg}, flare {shop.Soft?.Flare}");

        // Another thing's name isn't taken over.
        Report.Check("taken", !shop.Save("BlueJeans") && !shop.Save("no name!") && shop.Loaded == Flared, shop.StatusText);

        // A mail coif with a helmet on top, which goes where helmets go.
        shop.Start(SoftKind.Coif);
        shop.AddHard("SteelHelmet");
        foreach (var _ in Frames(5)) yield return null;
        bool onHead = shop.Hard?.Bone == "head" && Shown() == 2;
        saved = shop.Save(Coif);
        shop.Load(Coif);
        foreach (var _ in Frames(5)) yield return null;
        Report.Check("coif", onHead && saved && shop.Draft.Clothing is { Soft.Count: 1, Hard.Count: 1 } && Shown() == 2, $"bone {shop.Hard?.Bone}, {Shown()} shown, {shop.StatusText}");

        // From behind, a blow to the head has both in its way.
        var head = SkeletonHierarchy.BoneMap(shop.View.Preview)["head"];
        var world = SkeletonHierarchy.ComputeWorldMatrix(head);
        var at = world.GetTranslation() + new Vector3D<double>(0, 0.1, 0);
        var away = Vector3.Normalize(Vector3.Transform(-Vector3.UnitZ, BoneColliderMath.ExtractRotation(SkeletonHierarchy.ComputeWorldMatrix(shop.View.Preview))));
        bool hit = damage.Raycast(at + away.ToDouble() * 1.5, -away, 3f, out var where);
        var stack = hit ? damage.ArmorFor(where, -away) : [];
        Report.Check("stops", hit && stack.Count >= 2, $"hit {hit} {where.Bone}, {stack.Count} layers");

        // A model file is clicked onto the chest, moved, and hung on another bone without moving.
        shop.Start(SoftKind.Shirt);
        shop.AddHard("Assets/Models/roundshield.obj");
        foreach (var _ in Frames(5)) yield return null;
        var chest = SkeletonHierarchy.ComputeWorldMatrix(SkeletonHierarchy.BoneMap(shop.View.Preview)["chest"]).GetTranslation();
        bool placed = shop.PlaceAt(chest - away.ToDouble() * 2, away);
        foreach (var _ in Frames(5)) yield return null;
        Vector3D<double> Place() => clothes.VisualsOf(shop.Worn)[^1].Get<TransformComponent>().Position;
        double gap = ((Place() - chest).ToFloat() * new Vector3(1f, 1f, 1f)).Length();
        Report.Check("place", placed && Shown() == 2 && gap < 0.3 && Vector3.Dot((Place() - chest).ToFloat(), -away) > 0.03f, $"{gap:F3} m from the chest bone, on {shop.Hard?.Bone}");

        var to = Place() + new Vector3D<double>(0.05, 0.02, 0);
        shop.MoveTo(to, Quaternion.Identity, shop.Hard!.Scale);
        foreach (var _ in Frames(5)) yield return null;
        Report.Check("move", (Place() - to).Length < 0.004, $"{(Place() - to).Length:F4} m off");

        string wasOn = shop.Hard!.Bone;
        var before = Place();
        shop.MoveToBone("hips");
        foreach (var _ in Frames(5)) yield return null;
        Report.Check("bone", wasOn != "hips" && shop.Hard.Bone == "hips" && (Place() - before).Length < 0.1, $"{wasOn} to {shop.Hard.Bone}, {(Place() - before).Length:F4} m");

        // The model becomes an entity, and the part uses that.
        bool made = shop.SaveHard(Plate);
        foreach (var _ in Frames(5)) yield return null;
        Report.Check("entity", made && shop.Hard is { Entity: Plate, Mesh: "" } && proto.HasEntityPrototype(Plate) && Shown() == 2, shop.StatusText);
    }
}
