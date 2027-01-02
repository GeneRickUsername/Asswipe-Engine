using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.YAML;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Takes pictures of clothes in the Clothing Workshop, to look at. No test runs it. CLOTHING_PICTURES is the folder they go to, and CLOTHING_PICTURED says
/// which: "TrenchCoat+DressShirt:0.4,0.1,3.2,1 RomanHelmet:1.5,0.1,1.2,1.9", each with what is worn with it and the camera's yaw, pitch, distance and the height it looks at.
/// </summary>
[Scenario("clothing-pictures", Renders = true)]
public static class ClothingPicturesScenarios
{
    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        string folder = Environment.GetEnvironmentVariable("CLOTHING_PICTURES") ?? Path.Combine(Path.GetTempPath(), "clothing-pictures");
        Directory.CreateDirectory(folder);
        var shop = Sys<ClothingWorkshopSystem>();
        Sys<UiScreenSystem>().Show(ClothingWorkshopSystem.ScreenId);
        for (int i = 0; i < 20; i++) yield return null;
        if (Enum.TryParse<Asswipe.Shared.Prototypes.Body.HairCardPreset>(Environment.GetEnvironmentVariable("CLOTHING_HAIR"), true, out var hairPreset) && hairPreset != Asswipe.Shared.Prototypes.Body.HairCardPreset.None)
        {
            Sys<Asswipe.Client.Systems.MeshSetup.HairCardSystem>().ApplyPreset(shop.View.Preview, hairPreset);
            for (int i = 0; i < 10; i++) yield return null;
        }
        int taken = 0;
        var pieces = Sys<ArmorPieceSystem>();
        var more = new List<Entity>();
        foreach (string shot in (Environment.GetEnvironmentVariable("CLOTHING_PICTURED") ?? "TrenchCoat:0.4,0.1,3,1").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = shot.Split(':'), worn = parts[0].Split('+');
            float[] at = parts[1].Split(',').Select(n => float.Parse(n, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if (shop.Loaded != worn[0]) shop.Load(worn[0]);
            shop.WearWith(worn.Length > 1 ? worn[1] : string.Empty);
            foreach (var e in more) { pieces.Unequip(e); C.World.Destroy(e); }
            more.Clear();
            foreach (string id in worn.Skip(2))
            {
                var e = C.World.Create(new TransformComponent { Scale = Vector3.One }, new TransformDirtyComponent(), new ArmorPieceComponent { Name = id, Bone = "chest" }, ClothingDraft.Load(id, Sys<PrototypeManager>())!.Clothing);
                pieces.Wear(shop.View.Preview, e);
                more.Add(e);
            }
            (shop.View.Yaw, shop.View.Pitch, shop.View.Distance) = (at[0], at[1], at[2]);
            shop.View.FocusOffset = new(0f, at[3], 0.1f);
            for (int i = 0; i < 8; i++) yield return null;
            var chain = IoCManager.Resolve<VulkanContext>().PrimaryTarget.Swapchain;
            IoCManager.Resolve<VulkanTextureManager>().SaveSwapchainImageToPng(chain.SwapchainImages[chain.ImageIndex], chain.Extent.Width, chain.Extent.Height, chain.ImageFormat, Path.Combine(folder, $"{taken++:00}-{worn[0]}.png"));
        }
        Report.Check("taken", taken > 0, $"{taken} in {folder}");
    }
}
