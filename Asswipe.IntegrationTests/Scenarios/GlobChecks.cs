using Asswipe.Engine.Extensions;
using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Globs;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine;
using Asswipe.Shared.Prototypes.Spills;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// The puddle shaders on the real device: that their field is the one in <see cref="GlobField"/>, and that a pool and a film
/// drawn into a small g-buffer of their own come out where they should, once per pixel.
/// </summary>
public static unsafe class GlobChecks
{
    private const uint Size = 64;
    private const float Red = 0.8f;
    private static readonly SpillLookPrototype Look = new() { Ragged = 0f };

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public Vector4 At, Result; }

    public static void Run()
    {
        FieldMatches();
        Pool();
        Film();
    }

    public static GpuPuddle Patch(Vector3 at, float radius, float depth, Vector3? normal = null)
    {
        Vector3 n = normal ?? Vector3.UnitY;
        return new GpuPuddle
        {
            CenterReach = new Vector4(at, GlobField.Reach(radius, Look)),
            Color = new Vector4(Red, 0.4f, 0.2f, 0.9f),
            Params = new Vector4(at.X, at.Z, 0.05f, 0.5f),
            NormalDepth = new Vector4(n, depth),
            Along = new Vector4(Vector3.Normalize(Vector3.Cross(n, MathF.Abs(n.Z) < 0.9f ? Vector3.UnitZ : -Vector3.UnitX)), 0f),
        };
    }

    /// <summary>Two by two cells, all the same.</summary>
    private static GpuPuddle[] Square(float radius, float depth) =>
        [Patch(new(0.5f, 0, 0.5f), radius, depth), Patch(new(1.5f, 0, 0.5f), radius, depth), Patch(new(0.5f, 0, 1.5f), radius, depth), Patch(new(1.5f, 0, 1.5f), radius, depth)];

    // ------------------------------------------------------------------ the field

    private static void FieldMatches()
    {
        var random = new Random(5);
        float Any(float from, float to) => from + random.NextSingle() * (to - from);
        var puddles = Enumerable.Range(0, 60).Select(i => Patch(new(Any(0, 4), i % 4 == 0 ? Any(0, 1) : Any(0, 0.1f), Any(0, 4)), Any(0.1f, 0.8f), Any(0.001f, 0.4f),
            i % 4 == 0 ? Vector3.UnitX : Vector3.UnitY)).ToArray();
        new GlobLinker().Link(puddles, Look.PoolDepth);
        var points = Enumerable.Range(0, 2000).Select(_ =>
        {
            int i = random.Next(puddles.Length);
            var p = puddles[i];
            Vector3 u = new(p.Along.X, p.Along.Y, p.Along.Z), v = Vector3.Cross(u, p.Normal);
            return new Point { At = new Vector4(p.Center + u * Any(-1, 1) * p.Reach + v * Any(-1, 1) * p.Reach, i) };
        }).ToArray();

        var buffers = IoCManager.Resolve<VulkanBufferManager>();
        const MemoryPropertyFlags visible = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        using var puddleBuffer = buffers.CreateBuffer((ulong)(puddles.Length * sizeof(GpuPuddle)), BufferUsageFlags.StorageBufferBit, visible);
        using var pointBuffer = buffers.CreateBuffer((ulong)(points.Length * sizeof(Point)), BufferUsageFlags.StorageBufferBit, visible);
        puddles.CopyTo(puddleBuffer.GetMappedSpan<GpuPuddle>());
        points.CopyTo(pointBuffer.GetMappedSpan<Point>());
        var (skin, look) = GlobField.Constants(Look);
        Compute(puddleBuffer, pointBuffer, new PuddleRenderPass.PushConstants { Skin = skin, Look = look }, (uint)points.Length);

        float worst = 0f;
        int differ = 0, inside = 0;
        var results = pointBuffer.GetMappedSpan<Point>();
        for (int i = 0; i < points.Length; i++)
        {
            Vector3 at = new(points[i].At.X, points[i].At.Y, points[i].At.Z);
            var here = GlobField.At(puddles, (int)points[i].At.W, at, look);
            var there = results[i].Result;
            worst = MathF.Max(worst, MathF.Max(MathF.Abs(here.Total - there.X), MathF.Max(MathF.Abs(here.Level - there.Y), MathF.Abs(GlobField.Rise(here.Total, skin) - there.Z) * 0.1f)));
            if (here.Mine != there.W > 0.5f) differ++;
            if (here.Total > Look.Skin) inside++;
        }
        Report.Check("glob.field", worst < 1e-3f && differ <= 2 && inside > 500, $"{points.Length} points ({inside} in the skin), off by at most {worst:0.0000}, {differ} drawn by another patch");
    }

    private static void Compute(VulkanBuffer puddles, VulkanBuffer points, PuddleRenderPass.PushConstants push, uint count)
    {
        var context = IoCManager.Resolve<VulkanContext>();
        var buffers = IoCManager.Resolve<VulkanBufferManager>();
        var vk = context.Vk;
        var device = context.Device;
        using var compiler = new RuntimeShaderCompiler();
        byte[] code = compiler.LoadShaderFromFile("Assets/Shaders/glob_check.comp", ShaderKind.ComputeShader);

        var bindings = stackalloc DescriptorSetLayoutBinding[2];
        bindings[0] = new DescriptorSetLayoutBinding(0, DescriptorType.StorageBuffer, 1, ShaderStageFlags.ComputeBit, null);
        bindings[1] = new DescriptorSetLayoutBinding(1, DescriptorType.StorageBuffer, 1, ShaderStageFlags.ComputeBit, null);
        DescriptorSetLayoutCreateInfo setInfo = new() { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 2, PBindings = bindings };
        Must(vk.CreateDescriptorSetLayout(device, &setInfo, null, out var setLayout));
        PushConstantRange range = new() { StageFlags = ShaderStageFlags.ComputeBit, Size = (uint)sizeof(PuddleRenderPass.PushConstants) };
        PipelineLayoutCreateInfo layoutInfo = new() { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &setLayout, PushConstantRangeCount = 1, PPushConstantRanges = &range };
        Must(vk.CreatePipelineLayout(device, &layoutInfo, null, out var layout));

        ShaderModule module;
        fixed (byte* bytes = code)
        {
            ShaderModuleCreateInfo moduleInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)code.Length, PCode = (uint*)bytes };
            Must(vk.CreateShaderModule(device, &moduleInfo, null, out module));
        }
        byte* main = stackalloc byte[] { (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0 };
        ComputePipelineCreateInfo pipelineInfo = new()
        {
            SType = StructureType.ComputePipelineCreateInfo,
            Stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = main },
            Layout = layout,
        };
        Must(vk.CreateComputePipelines(device, default, 1, &pipelineInfo, null, out var pipeline));

        DescriptorSetAllocateInfo alloc = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = context.DescriptorPool, DescriptorSetCount = 1, PSetLayouts = &setLayout };
        Must(vk.AllocateDescriptorSets(device, &alloc, out var set));
        var infos = stackalloc DescriptorBufferInfo[2];
        infos[0] = new DescriptorBufferInfo { Buffer = puddles.Handle, Range = Vk.WholeSize };
        infos[1] = new DescriptorBufferInfo { Buffer = points.Handle, Range = Vk.WholeSize };
        WriteDescriptorSet write = new() { SType = StructureType.WriteDescriptorSet, DstSet = set, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = infos };
        vk.UpdateDescriptorSets(device, 1, &write, 0, null);
        write.DstBinding = 1;
        write.PBufferInfo = infos + 1;
        vk.UpdateDescriptorSets(device, 1, &write, 0, null);

        var cmd = buffers.BeginSingleTimeCommands();
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, pipeline);
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, layout, 0, 1, &set, 0, null);
        vk.CmdPushConstants(cmd, layout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(PuddleRenderPass.PushConstants), &push);
        vk.CmdDispatch(cmd, count, 1, 1);
        buffers.EndSingleTimeCommands(cmd);

        vk.DestroyPipeline(device, pipeline, null);
        vk.DestroyShaderModule(device, module, null);
        vk.DestroyPipelineLayout(device, layout, null);
        vk.DestroyDescriptorSetLayout(device, setLayout, null);
    }

    // ------------------------------------------------------------------ what comes out on screen

    private static void Pool()
    {
        const float depth = 0.3f, top = 0.303f;
        // From above, over the middle of the pool: every pixel lies on the water, is drawn once and faces up.
        var seen = Draw(Square(0.8f, depth), new Vector3(1f, 1.6f, 2.2f), new Vector3(1f, top, 1f), 0.5f);
        var inner = seen.Pixels.Where(p => p.At(top) is { } w && w.X is > 0.35f and < 1.65f && w.Z is > 0.35f and < 1.65f).ToList();
        float off = inner.Count == 0 ? 99f : inner.Max(p => MathF.Abs(p.World.Y - top));
        int uneven = inner.Count(p => MathF.Abs(p.Color.X - inner[0].Color.X) > 0.02f), tilted = inner.Count(p => p.Normal.Y < 0.98f);
        Report.Check("glob.pool", seen.Pools == 4 && inner.Count > 1000 && off < 0.01f && uneven == 0 && tilted == 0 && inner[0].Color.X > 0.5f,
            $"{seen.Pools} pools, {inner.Count} pixels, off its level by at most {off * 100f:0.00} cm, {uneven} uneven, {tilted} tilted, red {(inner.Count > 0 ? inner[0].Color.X : 0):0.00}");

        // From under the water, looking up at its top.
        seen = Draw(Square(0.8f, depth), new Vector3(1f, 0.1f, 1.2f), new Vector3(1f, top, 1f), 0.5f);
        off = seen.Pixels.Max(p => p.Depth <= 0f ? 99f : MathF.Abs(p.World.Y - top));
        tilted = seen.Pixels.Count(p => p.Normal.Y > -0.98f);
        Report.Check("glob.under", off < 0.01f && tilted == 0 && seen.Pixels.All(p => p.Color.X > 0.5f), $"off by at most {off * 100f:0.00} cm, {tilted} not facing down");
    }

    private static void Film()
    {
        // Covered cells of blood: no gap where four of them meet, nothing drawn twice, and the floor's depth stays.
        float radius = MathF.Min(Look.Widest, MathF.Sqrt(1f / MathF.PI) * Look.Widen);
        var seen = Draw(Square(radius, 0.003f), new Vector3(1f, 1.4f, 1.9f), new Vector3(1f, 0f, 1f), 0.5f);
        var inner = seen.Pixels.Where(p => p.At(0.006f) is { } w && w.X is > 0.35f and < 1.65f && w.Z is > 0.35f and < 1.65f).ToList();
        float least = inner.Count == 0 ? 0f : inner.Min(p => p.Color.X), most = inner.Count == 0 ? 0f : inner.Max(p => p.Color.X);
        Report.Check("glob.film", seen.Pools == 0 && inner.Count > 1000 && least > 0.45f && most - least < 0.15f && seen.Pixels.All(p => p.Depth == 0f),
            $"{seen.Pools} pools, {inner.Count} pixels, red {least:0.00} to {most:0.00}");
    }

    private readonly record struct Pixel(Vector4 Color, Vector3 Normal, float Depth, Vector3 World, Vector3 Eye, Vector3 Ray)
    {
        /// <summary>Where its ray crosses this height.</summary>
        public Vector3? At(float height) => (height - Eye.Y) / Ray.Y is var t && t > 0f ? Eye + Ray * t : null;
    }

    private sealed class Readable(VulkanContext c, Format format, ImageUsageFlags usage, ImageAspectFlags aspect)
        : VulkanRenderTarget(c.Vk, c.Device, c.PhysicalDevice, new Extent2D(Size, Size), format, usage | ImageUsageFlags.TransferSrcBit, aspect);

    private static (List<Pixel> Pixels, int Pools) Draw(GpuPuddle[] puddles, Vector3 eye, Vector3 at, float fov)
    {
        var context = IoCManager.Resolve<VulkanContext>();
        var buffers = IoCManager.Resolve<VulkanBufferManager>();
        var pass = IoCManager.Resolve<PuddleRenderPass>();
        var vk = context.Vk;
        // Reversed depth, like the game: 1 near, 0 far.
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(fov, 1f, 0.02f, 50f);
        (projection.M33, projection.M43) = (-1f - projection.M33, -projection.M43);
        var view = Matrix4x4.CreateLookAt(eye, at, Vector3.UnitY) * projection;
        Matrix4x4.Invert(view, out var back);

        var targets = new Readable[4];
        for (int i = 0; i < 3; i++) targets[i] = new Readable(context, Format.R8G8B8A8Unorm, ImageUsageFlags.ColorAttachmentBit, ImageAspectFlags.ColorBit);
        targets[3] = new Readable(context, context.FindDepthFormat(), ImageUsageFlags.DepthStencilAttachmentBit, ImageAspectFlags.DepthBit);
        using var read = buffers.CreateBuffer(Size * Size * 4 * 4, BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        int films = new GlobLinker().Link(puddles, Look.PoolDepth);
        pass.Stage(puddles, films, puddles.Length, Look, default);
        var cmd = buffers.BeginSingleTimeCommands();
        var attachments = stackalloc RenderingAttachmentInfo[4];
        for (int i = 0; i < 4; i++)
        {
            bool depth = i == 3;
            var layout = depth ? ImageLayout.DepthStencilAttachmentOptimal : ImageLayout.ColorAttachmentOptimal;
            Move(vk, cmd, targets[i], ImageLayout.Undefined, layout, depth);
            attachments[i] = new RenderingAttachmentInfo { SType = StructureType.RenderingAttachmentInfo, ImageView = targets[i].ImageView, ImageLayout = layout, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store };
        }
        var area = new Rect2D(new Offset2D(0, 0), new Extent2D(Size, Size));
        RenderingInfo info = new() { SType = StructureType.RenderingInfo, RenderArea = area, LayerCount = 1, ColorAttachmentCount = 3, PColorAttachments = attachments, PDepthAttachment = attachments + 3 };
        vk.CmdBeginRendering(cmd, &info);
        var port = new Viewport(0, 0, Size, Size, 0, 1);
        vk.CmdSetViewport(cmd, 0, 1, &port);
        vk.CmdSetScissor(cmd, 0, 1, &area);
        pass.Record(cmd, 0, Matrix4x4.CreateLookAt(Vector3.Zero, at - eye, Vector3.UnitY) * projection, eye.ToDouble());
        vk.CmdEndRendering(cmd);
        for (int i = 0; i < 4; i++)
        {
            bool depth = i == 3;
            Move(vk, cmd, targets[i], depth ? ImageLayout.DepthStencilAttachmentOptimal : ImageLayout.ColorAttachmentOptimal, ImageLayout.TransferSrcOptimal, depth);
            BufferImageCopy copy = new() { BufferOffset = Size * Size * 4 * (ulong)i, ImageSubresource = new ImageSubresourceLayers(depth ? ImageAspectFlags.DepthBit : ImageAspectFlags.ColorBit, 0, 0, 1), ImageExtent = new Extent3D(Size, Size, 1) };
            vk.CmdCopyImageToBuffer(cmd, targets[i].Image, ImageLayout.TransferSrcOptimal, read.Handle, 1, &copy);
        }
        buffers.EndSingleTimeCommands(cmd);

        var bytes = read.GetMappedSpan<byte>();
        var depths = MemoryMarshal.Cast<byte, float>(bytes[(int)(Size * Size * 12)..]);
        var pixels = new List<Pixel>();
        for (int i = 0; i < Size * Size; i++)
        {
            float x = (i % Size + 0.5f) / Size * 2f - 1f, y = (i / Size + 0.5f) / Size * 2f - 1f;
            Vector3 Unproject(float z) { var w = Vector4.Transform(new Vector4(x, y, z, 1f), back); return new Vector3(w.X, w.Y, w.Z) / w.W; }
            int n = (int)(Size * Size * 4) + i * 4;
            // Everything is blended over black, so what the red lost is what the normal lost.
            float solid = MathF.Max(1f / 255f, bytes[i * 4] / 255f / Red);
            pixels.Add(new Pixel(
                new Vector4(bytes[i * 4], bytes[i * 4 + 1], bytes[i * 4 + 2], 0f) / 255f,
                new Vector3(bytes[n], bytes[n + 1], bytes[n + 2]) / (127.5f * solid) - Vector3.One,
                depths[i], Unproject(depths[i]), eye, Vector3.Normalize(Unproject(0.5f) - eye)));
        }
        foreach (var t in targets) t.Dispose();
        return (pixels, pass.PoolCount);
    }

    internal static void Move(Vk vk, CommandBuffer cmd, VulkanRenderTarget target, ImageLayout from, ImageLayout to, bool depth)
    {
        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.MemoryWriteBit,
            DstAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit,
            OldLayout = from,
            NewLayout = to,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = target.Image,
            SubresourceRange = new ImageSubresourceRange(depth ? ImageAspectFlags.DepthBit : ImageAspectFlags.ColorBit, 0, 1, 0, 1),
        };
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.AllCommandsBit, PipelineStageFlags.AllCommandsBit, 0, 0, null, 0, null, 1, &barrier);
    }

    private static void Must(Result result)
    {
        if (result != Result.Success) throw new Exception($"Vulkan said {result}");
    }
}
