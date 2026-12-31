using System.Collections;
using System.Numerics;
using System.Runtime.InteropServices;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.Effects;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Mesh;
using Silk.NET.Vulkan;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Switches the effects on and off in the Station map, and looks at the pictures that each step makes.</summary>
[Scenario("effects", Renders = true)]
public static class EffectScenarios
{
    internal sealed class Picture(Half[] data, int width, int height)
    {
        public int Width => width;
        public int Height => height;
        public Vector4 At(int x, int y) => new((float)data[(y * width + x) * 4], (float)data[(y * width + x) * 4 + 1], (float)data[(y * width + x) * 4 + 2], (float)data[(y * width + x) * 4 + 3]);
        public IEnumerable<Vector4> All => Enumerable.Range(0, width * height).Select(i => At(i % width, i / width));
        public bool Fine => data.All(Half.IsFinite);
        public float Mean => All.Average(p => (p.X + p.Y + p.Z) / 3f);
        /// <summary>Share of pixels that aren't the same in another picture.</summary>
        public float Off(Picture other) => (float)All.Zip(other.All).Count(p => Vector4.Abs(p.First - p.Second) is var d && MathF.Max(d.X, MathF.Max(d.Y, d.Z)) > 0.02f) / (width * height);
    }

    internal static unsafe Picture Take(StorageImage image, ImageLayout layout = ImageLayout.General)
    {
        var (vulkan, buffers) = (IoCManager.Resolve<VulkanContext>(), IoCManager.Resolve<VulkanBufferManager>());
        var (width, height) = ((int)image.Width, (int)image.Height);
        vulkan.Vk.DeviceWaitIdle(vulkan.Device);
        using var read = buffers.CreateBuffer((ulong)(width * height * 8), BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        var cmd = buffers.BeginSingleTimeCommands();
        image.Move(cmd, layout, ImageLayout.TransferSrcOptimal);
        BufferImageCopy copy = new() { ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), ImageExtent = new Extent3D((uint)width, (uint)height, 1) };
        vulkan.Vk.CmdCopyImageToBuffer(cmd, image.Image, ImageLayout.TransferSrcOptimal, read.Handle, 1, &copy);
        image.Move(cmd, ImageLayout.TransferSrcOptimal, layout);
        buffers.EndSingleTimeCommands(cmd);
        return new Picture(MemoryMarshal.Cast<byte, Half>(read.GetMappedSpan<byte>()[..(width * height * 8)]).ToArray(), width, height);
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var (sp, settings) = (ScenarioApp.Sys<SinglePlayerSystem>(), ScenarioApp.Sys<GraphicsSettingsSystem>().Current);
        var (effects, mirrors, deferred) = (IoCManager.Resolve<PictureEffectsPass>(), IoCManager.Resolve<ReflectionPass>(), IoCManager.Resolve<DeferredRenderPass>());
        Picture Lit() => Take(deferred.HdrTarget, ImageLayout.ShaderReadOnlyOptimal);
        IEnumerable Wait(int frames) { for (int i = 0; i < frames; i++) yield return null; }

        bool playing = sp.PlayOnGround("Station");
        foreach (var _ in Wait(25)) yield return null;
        var (scene, shaped) = (Lit(), Take(effects.Shaped));
        Report.Check("draws", playing && scene.Fine && shaped.Fine && Take(effects.Bloom).Fine && Take(effects.Flare).Fine && scene.Mean > 0.001f, $"mean light {scene.Mean:0.000}, after the lens {shaped.Mean:0.000}, bloom {Take(effects.Bloom).Mean:0.000}, halos {Take(mirrors.Halo).Mean:0.000}, mirrored {Take(mirrors.Mirrored).Mean:0.000}. {sp.LastError}");

        var mirrored = Take(mirrors.Mirrored);
        int shiny = mirrored.All.Count(p => p.W >= 0f), rays = mirrored.All.Count(p => p.W > 0f && p.X + p.Y + p.Z > 0f);
        Report.Check("mirrors", mirrored.Fine && rays > 100, $"{shiny} of {mirrored.Width * mirrored.Height} mirror something, {rays} by rays");

        var dirt = Take(effects.Dirt);
        float clean = dirt.All.Count(p => p.X < 0.05f) / (float)(dirt.Width * dirt.Height);
        Report.Check("dirt", dirt.All.Any(p => p.X > 0.2f) && clean is > 0.3f and < 0.98f, $"{clean:P0} of the lens is clean");

        // Without depth of field and hot air the lens changes nothing.
        settings.DepthOfField = false;
        foreach (var _ in Wait(4)) yield return null;
        float sharp = Take(effects.Shaped).Off(Lit());
        var focus = ScenarioApp.Sys<CameraFocusSystem>();
        settings.DepthOfField = true;
        var rules = new Asswipe.Shared.Prototypes.Graphics.PictureEffectsPrototype { SharpTo = 0.7f };
        // Focused on something close: all behind it is soft.
        float was = focus.Distance;
        var aimed = CameraFocusSystem.Of(rules, 0.5f, 1f);
        focus.Held = aimed;
        foreach (var _ in Wait(4)) yield return null;
        float soft = Take(effects.Shaped).Off(Lit());
        focus.Held = null;
        Report.Check("focus", sharp < 0.001f && soft > 0.02f && was > 0.2f, $"focused at {was:0.0} m; {sharp:P1} of the pixels differ without it, {soft:P1} with it on something near");

        // Hot air a metre in front of the camera.
        settings.DepthOfField = false;
        var (eye, way) = (RenderFrameContext.CameraPosition, RenderFrameContext.CameraForward);
        var hot = ScenarioApp.C.World.Create(new TransformComponent { Position = (eye + way * 1f - RenderFrameContext.CameraUp * 0.3f).ToDouble(), Rotation = Quaternion.Identity, Scale = Vector3.One, WorldMatrix = Silk.NET.Maths.Matrix4X4.CreateTranslation((eye + way * 1f - RenderFrameContext.CameraUp * 0.3f).ToDouble()) },
            new HotAirComponent { Radius = 0.4f, Rise = 1.5f, Strength = 1.5f });
        foreach (var _ in Wait(4)) yield return null;
        int airs = effects.HotAirs.Count;
        float bent = Take(effects.Shaped).Off(Lit());
        ScenarioApp.C.World.Destroy(hot);
        foreach (var _ in Wait(4)) yield return null;
        float calm = Take(effects.Shaped).Off(Lit());
        Report.Check("heat", airs == 1 && bent > 0.002f && calm < 0.001f, $"{airs} hot, {bent:P1} of the pixels bent, {calm:P1} once it is gone");

        // Everything glows: it is bright, that spreads, and it lights the probes.
        var (before, bloom) = (Lit().Mean, Take(effects.Bloom).Mean);
        var things = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<RenderMeshComponent, TransformComponent>().WithNone<SkinnedMeshComponent>(), (Entity e) => things.Add(e));
        foreach (var e in things) e.Add(new GlowComponent { Strength = 20f });
        foreach (var _ in Wait(4)) yield return null;
        var (glowing, spread) = (Lit().Mean, Take(effects.Bloom).Mean);
        settings.Bloom = settings.LensFlares = false;
        foreach (var _ in Wait(4)) yield return null;
        float off = Take(effects.Bloom).Mean;
        Report.Check("glow", glowing > before + 0.5f && spread > bloom + 0.02f && off == 0f, $"mean light {before:0.00} and {glowing:0.00} glowing, bloom {bloom:0.00}, {spread:0.00}, and {off:0.00} switched off");

        // All of it off, and the cheap setting: it still draws.
        settings.Reflections = settings.LampHalos = settings.SmoothEdges = settings.HeatHaze = false;
        settings.Quality = GraphicsQuality.Low;
        foreach (var _ in Wait(4)) yield return null;
        bool plain = Lit().Fine;
        settings.Reflections = settings.LampHalos = settings.SmoothEdges = settings.HeatHaze = settings.Bloom = settings.LensFlares = settings.DepthOfField = true;
        foreach (var _ in Wait(4)) yield return null;
        var again = Take(mirrors.Mirrored);
        Report.Check("off", plain && Lit().Fine && again.Fine && again.All.All(p => p.W <= 0f), "drawn with everything off, and then on with the cheap setting");
    }
}
