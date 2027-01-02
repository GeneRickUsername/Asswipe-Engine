using System.Collections;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Editor;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Takes pictures of Plant Editor designs in the Plant Editor, to look at. No test runs it.
/// PLANT_PICTURES is the output folder and PLANT_PICTURED is a space-separated list of plant prototype IDs.
/// </summary>
[Scenario("plant-pictures", Renders = true)]
public static class PlantPicturesScenarios
{
    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        string folder = Environment.GetEnvironmentVariable("PLANT_PICTURES") ?? Path.Combine(Path.GetTempPath(), "plant-pictures");
        Directory.CreateDirectory(folder);
        var ed = Sys<PlantEditorSystem>();
        Sys<UiScreenSystem>().Show(PlantEditorSystem.ScreenId);
        for (int i = 0; i < 16; i++) yield return null;

        int taken = 0;
        string[] ids = (Environment.GetEnvironmentVariable("PLANT_PICTURED") ?? "SaguaroCactus BarrelCactus BaobabTree StonePine OliveTree TreeFern Agave Lavender Poppy CottonGrass")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (string id in ids)
        {
            ed.Load(id);
            for (int i = 0; i < 10; i++) yield return null;
            var chain = IoCManager.Resolve<VulkanContext>().PrimaryTarget.Swapchain;
            IoCManager.Resolve<VulkanTextureManager>().SaveSwapchainImageToPng(
                chain.SwapchainImages[chain.ImageIndex], chain.Extent.Width, chain.Extent.Height, chain.ImageFormat,
                Path.Combine(folder, $"{taken++:00}-{id}.png"));
        }
        Report.Check("taken", taken > 0, $"{taken} in {folder}");
    }
}
