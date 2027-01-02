using System.Collections;
using System.Numerics;
using System.Runtime.InteropServices;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems.Planet;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Vulkan;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Loads the Sky map, waits for the moon to come into view, and looks at what was drawn there.</summary>
[Scenario("sky", Renders = true)]
public static class SkyScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    private const float InView = 0.8f;

    /// <summary>The picture before it is brought down to what a screen shows.</summary>
    internal sealed class Picture(Half[] data, int width, int height)
    {
        public int Width => width;
        public int Height => height;
        public Vector3 At(int x, int y) => new((float)data[(y * width + x) * 4], (float)data[(y * width + x) * 4 + 1], (float)data[(y * width + x) * 4 + 2]);
        public float Light(int x, int y) => x < 0 || y < 0 || x >= width || y >= height ? 0f : Vector3.Dot(At(x, y), new Vector3(0.2126f, 0.7152f, 0.0722f));
    }

    internal static unsafe Picture Take()
    {
        var vulkan = IoCManager.Resolve<VulkanContext>();
        var buffers = IoCManager.Resolve<VulkanBufferManager>();
        var target = IoCManager.Resolve<DeferredRenderPass>().HdrTarget;
        var (width, height) = ((int)target.Extent.Width, (int)target.Extent.Height);
        vulkan.Vk.DeviceWaitIdle(vulkan.Device);
        using var read = buffers.CreateBuffer((ulong)(width * height * 8), BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        var cmd = buffers.BeginSingleTimeCommands();
        GlobChecks.Move(vulkan.Vk, cmd, target, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal, false);
        BufferImageCopy copy = new() { ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), ImageExtent = new Extent3D((uint)width, (uint)height, 1) };
        vulkan.Vk.CmdCopyImageToBuffer(cmd, target.Image, ImageLayout.TransferSrcOptimal, read.Handle, 1, &copy);
        GlobChecks.Move(vulkan.Vk, cmd, target, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal, false);
        buffers.EndSingleTimeCommands(cmd);
        return new Picture(MemoryMarshal.Cast<byte, Half>(read.GetMappedSpan<byte>()[..(width * height * 8)]).ToArray(), width, height);
    }

    /// <summary>Where a direction ends up in the picture, from -1 to 1. Null behind the camera.</summary>
    private static Vector2? Seen(Vector3 direction)
    {
        var at = Vector4.Transform(new Vector4(RenderFrameContext.CameraPosition + direction * 1000f, 1f), RenderFrameContext.ViewProjectionMatrix);
        return at.W > 0f ? new Vector2(at.X, at.Y) / at.W : null;
    }

    /// <summary>Turns the player round from the wormhole, to the side the sun and the moon pass on, and looks up at them.</summary>
    internal static IEnumerable LookSouth(Entity player)
    {
        player.Get<CombatMovementComponent>().Yaw = player.Get<AimComponent>().Yaw += MathF.PI;
        player.Get<AimComponent>().Pitch = 0.7f;
        for (int i = 0; i < 20; i++) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Sky");
        for (int i = 0; i < 20; i++) yield return null;
        foreach (var _ in LookSouth(sp.PlayerEntity)) yield return null;
        var solar = Sys<SolarSystemSystem>();
        var sky = Sys<SkySystem>();
        var place = solar.Place(default);
        Report.Check("load", playing && place != Entity.Null && sky.Seen.Count == 3, $"{sp.LastError} {sky.Seen.Count} bodies");
        if (place == Entity.Null) yield break;

        // Look through a year for a time when the moon is in view, by night or by day.
        bool Find(bool night, out double time)
        {
            var at = place.Get<SkyPlaceComponent>();
            for (time = 0; time < 400 * 86400.0; time += 600)
            {
                var seen = solar.Seen(at, time);
                var moon = seen.First(s => s.Body.Id == "Moon");
                float sun = seen.First(s => s.Body.Star).Direction.Y;
                if (moon.Direction.Y > 0.12f && (night ? sun < -0.3f : sun > 0.3f) && Seen(moon.Direction) is { } p && MathF.Abs(p.X) < InView && MathF.Abs(p.Y) < InView) return true;
            }
            return false;
        }

        foreach (bool night in new[] { true, false })
        {
            string name = night ? "night" : "day";
            bool found = Find(night, out double time);
            Report.Check(name + ".moon-in-view", found);
            if (!found) continue;
            place.Get<SkyPlaceComponent>().Speed = 0;
            solar.SetTime(ref place.Get<SkyPlaceComponent>(), time);
            for (int i = 0; i < 6; i++) yield return null;

            var moon = sky.Seen.First(s => s.Body.Id == "Moon");
            Entity light = Entity.Null;
            ScenarioApp.C.World.Query(new QueryDescription().WithAll<Asswipe.Shared.Components.Graphics.LightComponent, TransformComponent>(), (Entity e, ref Asswipe.Shared.Components.Graphics.LightComponent l) => { if (l.LightType == Asswipe.Shared.Components.Graphics.LightType.Directional) light = e; });
            Vector3 shines = Vector3.Transform(Vector3.UnitZ, light.Get<TransformComponent>().Rotation), sun = sky.Seen.First(s => s.Body.Star).Direction;
            Report.Check(name + ".light", Vector3.Dot(shines, sun) > 0.9999f, $"light from {shines}, sun at {sun}");

            var picture = Take();
            var where = Seen(moon.Direction)!.Value;
            int cx = (int)((where.X * 0.5f + 0.5f) * picture.Width), cy = (int)((where.Y * 0.5f + 0.5f) * picture.Height);
            // Its brightest point is on the disc, and the sky beside it is darker.
            float best = 0f, around = 0f;
            int lit = 0;
            for (int y = -20; y <= 20; y++)
                for (int x = -20; x <= 20; x++)
                {
                    float l = picture.Light(cx + x, cy + y), off = MathF.Sqrt(x * x + y * y);
                    // Moon disc stretches to ~8-9 px near the screen edges under wide-angle perspective, so check off < 10f for a crescent limb.
                    if (off < 10f) best = MathF.Max(best, l);
                    if (off is > 12f and < 18f) around += l / 565f;
                }
            for (int y = -20; y <= 20; y++) for (int x = -20; x <= 20; x++) if (picture.Light(cx + x, cy + y) > around + (best - around) * 0.25f) lit++;
            Report.Check(name + ".moon", best > around * 1.05f + 0.002f && lit is > 1 and < 160, $"at {cx},{cy}: {best:0.000} against {around:0.000}, {lit} bright pixels");

            // Stars: single bright pixels in the dark part of the sky.
            var large = sky.Seen.Where(s => s.Body.Star || s.Body.Id == "Moon").Select(s => Seen(s.Direction)).OfType<Vector2>()
                .Select(p => (p * 0.5f + new Vector2(0.5f)) * new Vector2(picture.Width, picture.Height)).ToList();
            int stars = 0, looked = 0;
            for (int y = 2; y < picture.Height / 3; y++)
                for (int x = 2; x < picture.Width - 2; x++)
                {
                    if (large.Any(p => Vector2.Distance(p, new Vector2(x, y)) < 20f)) continue;
                    looked++;
                    float l = picture.Light(x, y);
                    if (l > 0.03f && l > 3f * picture.Light(x + 2, y) && l > 3f * picture.Light(x - 2, y)) stars++;
                }
            Report.Check(name + ".stars", night ? stars > 20 && stars < looked / 50 : stars == 0, $"{stars} in {looked} pixels");
        }
        sp.Leave();
    }
}
