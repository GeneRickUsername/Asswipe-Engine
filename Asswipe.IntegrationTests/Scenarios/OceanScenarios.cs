using System.Collections;
using System.Numerics;
using System.Runtime.InteropServices;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Context;
using Asswipe.Client.Graphics.Effects;
using Asswipe.Client.Graphics.Ocean;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Client.Systems;
using Asswipe.Client.Systems.Ground;
using Asswipe.Client.Systems.Movement;
using Asswipe.Client.Systems.Ocean;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Graphics;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Data.Ocean;
using Asswipe.Shared.Systems.Ground;
using Asswipe.Shared.Systems.Ocean;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Loads the Sky map and looks at the sea of its planet from above, from below and from far away.</summary>
[Scenario("ocean", Small = true, Renders = true)]
public static class OceanScenarios
{
    private const int Water = 14;

    /// <summary>The finest level of all layers.</summary>
    private static unsafe Vector4[] Take(LayeredImage image)
    {
        var (vulkan, buffers) = (IoCManager.Resolve<VulkanContext>(), IoCManager.Resolve<VulkanBufferManager>());
        vulkan.Vk.DeviceWaitIdle(vulkan.Device);
        uint points = image.Size * image.Size * image.Layers;
        using var read = buffers.CreateReadBuffer(points * 8, BufferUsageFlags.TransferDstBit);
        var cmd = buffers.BeginSingleTimeCommands();
        image.Move(cmd, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal);
        BufferImageCopy copy = new() { ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, image.Layers), ImageExtent = new Extent3D(image.Size, image.Size, 1) };
        vulkan.Vk.CmdCopyImageToBuffer(cmd, image.Image, ImageLayout.TransferSrcOptimal, read.Handle, 1, &copy);
        image.Move(cmd, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal);
        buffers.EndSingleTimeCommands(cmd);
        var halves = MemoryMarshal.Cast<byte, Half>(read.GetMappedSpan<byte>()[..(int)(points * 8)]);
        var values = new Vector4[points];
        for (int i = 0; i < points; i++) values[i] = new Vector4((float)halves[i * 4], (float)halves[i * 4 + 1], (float)halves[i * 4 + 2], (float)halves[i * 4 + 3]);
        return values;
    }

    private static unsafe byte[] Take(VulkanRenderTarget target)
    {
        var (vulkan, buffers) = (IoCManager.Resolve<VulkanContext>(), IoCManager.Resolve<VulkanBufferManager>());
        vulkan.Vk.DeviceWaitIdle(vulkan.Device);
        ulong bytes = target.Width * target.Height * 4;
        using var read = buffers.CreateReadBuffer(bytes, BufferUsageFlags.TransferDstBit);
        var cmd = buffers.BeginSingleTimeCommands();
        GlobChecks.Move(vulkan.Vk, cmd, target, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal, false);
        BufferImageCopy copy = new() { ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), ImageExtent = new Extent3D(target.Width, target.Height, 1) };
        vulkan.Vk.CmdCopyImageToBuffer(cmd, target.Image, ImageLayout.TransferSrcOptimal, read.Handle, 1, &copy);
        GlobChecks.Move(vulkan.Vk, cmd, target, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal, false);
        buffers.EndSingleTimeCommands(cmd);
        return read.GetMappedSpan<byte>()[..(int)bytes].ToArray();
    }

    /// <summary>Share of the picture that is water, and how much its normals differ from each other.</summary>
    private static (float Share, float Rough) Seen()
    {
        var deferred = IoCManager.Resolve<DeferredRenderPass>();
        byte[] material = Take(deferred.GBufferRT2), normal = Take(deferred.GBufferRT1);
        var ways = new List<Vector3>();
        for (int i = 0; i < material.Length; i += 4) if (material[i + 2] == Water) ways.Add(new Vector3(normal[i], normal[i + 1], normal[i + 2]) / 127.5f - Vector3.One);
        if (ways.Count == 0) return (0f, 0f);
        var mean = ways.Aggregate(Vector3.Zero, (a, b) => a + b) / ways.Count;
        return (ways.Count * 4f / material.Length, MathF.Sqrt(ways.Average(w => Vector3.DistanceSquared(w, mean))));
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var (sp, ground, ocean) = (ScenarioApp.Sys<SinglePlayerSystem>(), ScenarioApp.Sys<GroundSystem>(), ScenarioApp.Sys<OceanDrawSystem>());
        IoCManager.Resolve<BounceLightPass>().Enabled = false; // the sea doesn't need it, and some versions of the software renderer crash in it on this map
        bool playing = sp.Play("Sky");
        for (int i = 0; i < 10; i++) yield return null;
        var planet = ground.Nearest(default, out var frame);
        for (var watch = System.Diagnostics.Stopwatch.StartNew(); !ocean.Drawn(planet) && watch.Elapsed.TotalSeconds < 60;) yield return null;
        Report.Check("ready", playing && ocean.Drawn(planet), sp.LastError ?? "");
        if (!ocean.Drawn(planet)) yield break;

        // The deep sea nearest to where the map begins.
        var shape = ground.Of(planet.Get<PlanetComponent>());
        double level = SeaSystem.Level(planet.Get<PlanetComponent>(), shape);
        var here = Vector3D.Normalize(frame.In(default));
        var random = new Random(3);
        var up = Enumerable.Range(0, 20000).Select(_ => Vector3D.Normalize(new Vector3D<double>(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5)))
            .Where(d => level - shape.Radius - shape.At(d).Height > 15).MaxBy(d => Vector3D.Dot(d, here));
        double depth = level - shape.Radius - shape.At(up).Height;

        // A camera of our own.
        var world = ScenarioApp.C.World;
        var camera = world.Create(new CameraComponent { FieldOfView = 60f, NearClip = 0.05f, FarClip = 10000f }, new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One });
        ScenarioApp.Sys<AimCameraSystem>().Disable();
        for (int i = 0; i < 2; i++) yield return null;
        world.Query(new QueryDescription().WithAll<CameraComponent>(), (Entity e, ref CameraComponent c) => c.IsActive = e == camera);
        var tree = ScenarioApp.Sys<GroundDrawSystem>().Trees[planet];
        IEnumerable Look(double over, float pitch)
        {
            Vector3 over_ = Vector3.Normalize(frame.OutWay(up).ToFloat()), level_ = Vector3.Normalize(Vector3.Cross(over_, MathF.Abs(over_.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY));
            Vector3 way = level_ * MathF.Cos(pitch) + over_ * MathF.Sin(pitch), top = over_ * MathF.Cos(pitch) - level_ * MathF.Sin(pitch);
            Matrix4x4.Invert(Matrix4x4.CreateLookAt(Vector3.Zero, way, top), out var turn);
            ref var place = ref camera.Get<TransformComponent>();
            (place.Position, place.Rotation) = (frame.Out(up * (level + over)), Quaternion.CreateFromRotationMatrix(turn));
            place.WorldMatrix = place.LocalMatrix;
            int frames = 0;
            for (var watch = System.Diagnostics.Stopwatch.StartNew(); frames < 5 || !tree.Settled && watch.Elapsed.TotalSeconds < 20; frames++) yield return null;
        }

        foreach (var _ in Look(3, -0.5f)) yield return null;
        var above = Seen();
        Report.Check("above", above.Share > 0.8f && above.Rough > 0.05f, $"{above.Share:P0} of the picture is water, its normals spread by {above.Rough:0.000}, {depth:0} m deep, seen from {(RenderFrameContext.Eye - frame.Middle).Length - level:0.0} m over it");

        var waves = ocean.WavesOf(planet)!;
        var (shift, slope) = (Take(waves.Shift), Take(waves.Slope));
        float worst = 0f, highest = 0f;
        for (int cascade = 0; cascade < WaveSpectrum.Cascades; cascade++)
        for (int i = 0; i < 6; i++)
        {
            int x = random.Next(WaveSpectrum.Size), y = random.Next(WaveSpectrum.Size), at = (cascade * WaveSpectrum.Size + y) * WaveSpectrum.Size + x;
            var right = waves.Spectrum.At(cascade, new Vector2(x, y) * waves.Spectrum.Tile(cascade) / WaveSpectrum.Size, waves.Time);
            float size = MathF.Sqrt(waves.Spectrum.HeightVariance[cascade]), steep = MathF.Sqrt(waves.Spectrum.SlopeVariance[cascade]);
            worst = MathF.Max(worst, MathF.Abs(shift[at].Y - right.Height) / size);
            worst = MathF.Max(worst, Vector2.Distance(new Vector2(shift[at].X, shift[at].Z), right.Shift) / size);
            worst = MathF.Max(worst, Vector2.Distance(new Vector2(slope[at].X, slope[at].Y), right.Slope) / steep);
            highest = MathF.Max(highest, MathF.Abs(right.Height));
        }
        Report.Check("waves", waves.Made > 0 && worst < 0.05f && highest > 0.05f, $"at most {worst:P1} of a usual wave off, highest {highest:0.00} m");

        foreach (var _ in Look(-6, -1f)) yield return null;
        var floor = Seen();
        Report.Check("floor", floor.Share == 0f, $"{floor.Share:P0} of the floor is painted as water");

        // The lit picture with water that takes light, and as it would be if it took none. The murk isn't in either.
        Vector3 Mean()
        {
            var lit = EffectScenarios.Take(IoCManager.Resolve<DeferredRenderPass>().HdrTarget, ImageLayout.ShaderReadOnlyOptimal);
            var sum = lit.All.Aggregate(Vector4.Zero, (a, b) => a + b) / (lit.Width * lit.Height);
            return new Vector3(sum.X, sum.Y, sum.Z);
        }
        IEnumerable Both(List<Vector3> into)
        {
            var real = planet.Get<OceanComponent>();
            foreach (var takes in new[] { real.Absorbs, Vector3.Zero })
            {
                (planet.Get<OceanComponent>().Absorbs, planet.Get<OceanComponent>().Murk) = (takes, 0f);
                for (int i = 0; i < 4; i++) yield return null;
                into.Add(Mean());
            }
            planet.Get<OceanComponent>() = real;
        }
        var sunken = new List<Vector3>();
        foreach (var _ in Both(sunken)) yield return null;
        var left = sunken[0] / sunken[1];
        Report.Check("sunken", sunken[1].X > 1e-4f && left.X < 0.3f && left.Y > left.X * 2f && left.Z > left.Y && left.Z < 1f, $"of the light on the floor {left} is left, {sunken[1]} without water");

        foreach (var _ in Look(-6, 1.2f)) yield return null;
        var below = Seen();
        Report.Check("below", below.Share > 0.8f, $"{below.Share:P0} of the picture is water");

        var above_ = new List<Vector3>();
        foreach (var _ in Both(above_)) yield return null;
        Report.Check("window", above_[1].Z > 1e-3f, $"{above_[1]} comes in from above");

        // The bottom is seen through shallow water.
        var deep = up;
        up = Enumerable.Range(0, 20000).Select(_ => Vector3D.Normalize(new Vector3D<double>(random.NextDouble() - 0.5, random.NextDouble() - 0.5, random.NextDouble() - 0.5)))
            .Where(d => level - shape.Radius - shape.At(d).Height is > 1.5 and < 4).MaxBy(d => Vector3D.Dot(d, here));
        foreach (var _ in Look(6, -1.3f)) yield return null;
        var shallow = new List<Vector3>();
        foreach (var _ in Both(shallow)) yield return null;
        left = shallow[0] / shallow[1];
        Report.Check("clear", shallow[1].X > 1e-3f && left.X < 0.8f && left.Z > left.X + 0.1f && left.Z < 1f, $"of the light of the bottom, {level - shape.Radius - shape.At(up).Height:0.0} m deep, {left} is left, {shallow[1]} without water");
        up = deep;

        // Under water the lens is murky, and the wet lens dries.
        var (effects, lens) = (IoCManager.Resolve<PictureEffectsPass>(), ScenarioApp.Sys<LensWaterSystem>());
        float Changed() => EffectScenarios.Take(effects.Shaped).Off(EffectScenarios.Take(IoCManager.Resolve<DeferredRenderPass>().HdrTarget, ImageLayout.ShaderReadOnlyOptimal));
        ScenarioApp.Sys<GraphicsSettingsSystem>().Current.DepthOfField = false;
        foreach (var _ in Look(-3, 0f)) yield return null;
        float murk = Changed();
        Report.Check("murk", lens.Over < -1f && murk > 0.5f && lens.Lens.Wet == 0f, $"{lens.Over:0.0} m over the water, {murk:P0} of the picture is changed, lit by {ScenarioApp.Sys<BounceLightSystem>().Pass.Sea.Murk}");
        camera.Get<TransformComponent>().Position = frame.Out(up * (level + 3));
        camera.Get<TransformComponent>().WorldMatrix = camera.Get<TransformComponent>().LocalMatrix;
        for (int i = 0; i < 2; i++) yield return null;
        float wet = lens.Lens.Wet, bent = Changed();
        for (float t = 0; t < 12f && lens.Lens.Wet > 0f; t += ScenarioApp.LastDelta) yield return null;
        yield return null;
        float dry = Changed();
        Report.Check("drops", wet > 0.8f && bent > 0.02f && dry < 0.001f, $"wet {wet:0.00}, {bent:P1} of the picture is bent, {dry:P1} once it is dry");

        foreach (var _ in Look(planet.Get<OceanComponent>().WaveReach + 200, -1.4f)) yield return null;
        int made = waves.Made;
        for (int i = 0; i < 5; i++) yield return null;
        var far = Seen();
        Report.Check("far", waves.Made == made && far.Share > 0.2f, $"waves made {waves.Made - made} times more, {far.Share:P0} of the picture is water");
        sp.Leave();
    }
}
