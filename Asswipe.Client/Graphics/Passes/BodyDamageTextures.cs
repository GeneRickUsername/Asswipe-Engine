using System.Runtime.InteropServices;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Per-body damage textures: one 512x512 RGBA8 layer per body that has been hit, sampled on the mesh's UV0 in the
/// g-buffer pass:
/// <list type="bullet">
/// <item><b>R</b> damage (how deep the flesh is hurt) and <b>G</b> dirt. The CPU owns these: it paints them and uploads them.</item>
/// <item><b>B</b> fluid amount (255 = a full film) and <b>A</b> fluid type (<see cref="FluidNone"/>, <see cref="FluidWater"/>,
/// <see cref="FluidBlood"/>). The GPU owns these: blood running down the skin (<see cref="BloodFlowPass"/>) adds to them in
/// place, and fluid the CPU paints is added on the GPU too, so neither overwrites the other.</item>
/// </list>
/// <para>
/// All layers live in ONE texture array bound once per frame (g-buffer set 2, binding 3), and each instance carries its
/// layer index in <c>InstanceData.DamageLayer</c>. So bodies that were hit still share the same instanced draw call as
/// every other copy of the mesh: there is no per-body descriptor set and no batch split. Layer 0 is kept blank and means
/// "no damage texture" (the shader skips the read). The image stays in GENERAL layout: the g-buffer samples it as RGBA8,
/// and compute writes it through an R32_UINT view of the same texels (<see cref="StorageView"/>), one packed texel per uint.
/// </para>
/// <para>
/// A layer is handed out the first time a body is painted (<see cref="Acquire"/>). The CPU keeps each layer's pixels:
/// R and G as they are, and in B and A the fluid painted since the last upload (amount and type) that has yet to be
/// added. Painting marks a dirty rectangle, and <see cref="RecordUploads"/> sends only those rectangles, merged in by a
/// compute pass (body_damage_merge.comp): R and G replace the GPU's, and the fluid is added to what each texel already
/// holds, up to full. What does not fit is counted per layer and fluid, and comes back a few frames later
/// (<see cref="TakeFluidOverflow"/>), so the painter can throw it off the skin as drops. When every layer is in use, the
/// body painted longest ago gives its layer up (its marks disappear). Layers of despawned bodies are freed.
/// </para>
/// </summary>
public sealed unsafe class BodyDamageTextures : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;

    /// <summary>Width and height of one body's damage texture.</summary>
    public const int Size = 512;

    /// <summary>Bodies that can carry a damage texture at once (array layers 1..MaxBodies; 33 MB of VRAM in all).</summary>
    public const int MaxBodies = 32;

    public const int Layers = MaxBodies + 1;

    public const int BytesPerLayer = Size * Size * 4;

    /// <summary>Staging bytes one frame may upload (four whole layers). Larger backlogs finish over the next frames.</summary>
    public const int MaxUploadBytesPerFrame = 4 * BytesPerLayer;

    /// <summary>
    /// Channels of a texel (RGBA8_UNORM / R32_UINT):
    /// R = damage (0..255), G = bottom coating amount (0..255; legacy ChannelDirt),
    /// B = top fluid/coating amount (0..255; ChannelFluid),
    /// A = packed 4-bit substance IDs: low nibble (A &amp; 0x0F) = topID, high nibble (A &gt;&gt; 4) = bottomID.
    /// When bottomID == 0 and G &gt; 0, the bottom layer defaults to earthy Dirt/Mud for 100% compatibility.
    /// </summary>
    public const int ChannelDamage = 0, ChannelDirt = 1, ChannelFluid = 2, ChannelFluidType = 3;

    /// <summary>
    /// 4-bit substance IDs (0..15) packed into A (low nibble = topID, high nibble = bottomID).
    /// Must match gbuffer_body.glsl, blood_flow.comp, and body_damage_merge.comp.
    /// </summary>
    public const byte FluidNone = 0, FluidWater = 1, FluidBlood = 2, FluidOther = 3,
        FluidMud = 4, FluidDirt = 5, FluidSnow = 6, FluidAsh = 7, FluidOil = 8;

    /// <summary>Substance IDs counted apart in overflow readbacks.</summary>
    public const int FluidTypes = 9;

    public static byte TopType(byte packedTypes) => (byte)(packedTypes & 0x0F);
    public static byte BottomType(byte packedTypes) => (byte)((packedTypes >> 4) & 0x0F);
    public static byte PackTypes(byte topType, byte bottomType) => (byte)((topType & 0x0F) | ((bottomType & 0x0F) << 4));

    /// <summary>Fluid amount (B) of a full texel.</summary>
    public const int FluidFull = 255;

    private sealed class Layer
    {
        public readonly int Index;
        public readonly byte[] Pixels = new byte[BytesPerLayer];
        public Entity Owner = Entity.Null;
        public ulong LastPainted;
        /// <summary>False until the cleared layer reached the GPU once; the body draws without it until then.</summary>
        public bool Resident;
        /// <summary>The next upload sets B and A to what the CPU holds instead of adding (a fresh or washed layer).</summary>
        public bool SetFluid;
        /// <summary>The next upload replaces G (bottom coating) with CPU values (used by Fill(ChannelDirt, ...)).</summary>
        public bool SetBottom;
        /// <summary>The next upload washes other coatings off where the new fluid is painted (water/fluid immersion).</summary>
        public bool WashFluid;
        // Dirty rectangle in texels, max exclusive. Empty when x0 >= x1.
        public int X0, Y0, X1, Y1;

        public Layer(int index) => Index = index;
        public bool Dirty => X0 < X1 && Y0 < Y1;
        public void MarkAll() { X0 = 0; Y0 = 0; X1 = Size; Y1 = Size; }
        public void ClearDirty() { X0 = Y0 = X1 = Y1 = 0; }
    }

    private readonly Layer[] _layers = new Layer[Layers]; // [0] unused (the blank layer)
    private readonly Dictionary<Entity, Layer> _byEntity = new();
    private ulong _paintCounter;
    private uint _frameCounter;

    public Image Image { get; private set; }
    /// <summary>RGBA8 view of every layer (what the g-buffer samples, in GENERAL layout).</summary>
    public ImageView ImageView { get; private set; }
    public Sampler Sampler { get; private set; }
    /// <summary>R32_UINT view of every layer: one packed texel per uint (compute reads and adds to the fluid in place).</summary>
    public ImageView StorageView { get; private set; }
    private DeviceMemory _memory;

    public VulkanBuffer Staging { get; private set; } = null!;
    /// <summary>Fluid that did not fit, per frame region, layer and fluid type (host-read after the frame's fence).</summary>
    public VulkanBuffer Overflow { get; private set; } = null!;
    public uint FrameRegionCount { get; private set; } = 1;

    private DescriptorSetLayout _setLayout;
    private PipelineLayout _pipelineLayout;
    private Pipeline _pipeline;
    private DescriptorPool _pool;
    private DescriptorSet _set;
    private bool _initialized;

    [StructLayout(LayoutKind.Sequential)]
    private struct MergePush
    {
        public uint Layer, X0, Y0, Width, Height, StagingOffset, Flags, OverflowBase;
    }

    /// <summary>Bodies holding a layer right now.</summary>
    public int ActiveBodies => _byEntity.Count;

    /// <summary>Bytes copied by the last <see cref="RecordUploads"/>.</summary>
    public int LastUploadBytes { get; private set; }

    /// <summary>Fluid units (of <see cref="FluidFull"/> a texel) that did not fit so far (tests, debug).</summary>
    public long OverflowUnits { get; private set; }

    public void Initialize(uint framesInFlight = 2)
    {
        FrameRegionCount = Math.Max(1u, framesInFlight);
        for (int i = 1; i <= MaxBodies; i++) _layers[i] = new Layer(i);

        Staging = _buffer.CreateBuffer(
            size: FrameRegionCount * (ulong)MaxUploadBytesPerFrame,
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        Overflow = _buffer.CreateBuffer(
            size: FrameRegionCount * (ulong)(Layers * FluidTypes * sizeof(uint)),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        Overflow.GetMappedSpan<byte>().Clear();

        CreateImage();
        CreatePipeline();
        _initialized = true;
    }

    // =========================================================================================================
    // Image: RGBA8 for sampling, R32_UINT for compute, one set of texels
    // =========================================================================================================

    private void CreateImage()
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        ImageCreateInfo info = new()
        {
            SType = StructureType.ImageCreateInfo,
            Flags = ImageCreateFlags.CreateMutableFormatBit,
            ImageType = ImageType.Type2D,
            Format = Format.R8G8B8A8Unorm,
            Extent = new Extent3D(Size, Size, 1),
            MipLevels = 1,
            ArrayLayers = Layers,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.StorageBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined
        };
        if (vk.CreateImage(device, &info, null, out Image image) != Result.Success) throw new Exception("[BodyDamageTextures] Failed to create the image.");
        Image = image;
        vk.GetImageMemoryRequirements(device, image, out MemoryRequirements req);
        MemoryAllocateInfo alloc = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = req.Size,
            MemoryTypeIndex = _buffer.FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        if (vk.AllocateMemory(device, &alloc, null, out _memory) != Result.Success) throw new Exception("[BodyDamageTextures] Failed to allocate the image.");
        vk.BindImageMemory(device, image, _memory, 0);

        ImageView = CreateView(Format.R8G8B8A8Unorm);
        StorageView = CreateView(Format.R32Uint);

        SamplerCreateInfo sampler = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.Repeat,
            AddressModeV = SamplerAddressMode.Repeat,
            AddressModeW = SamplerAddressMode.Repeat,
            MaxLod = 0f
        };
        if (vk.CreateSampler(device, &sampler, null, out Sampler s) != Result.Success) throw new Exception("[BodyDamageTextures] Failed to create the sampler.");
        Sampler = s;

        // Everything starts blank, in GENERAL for good.
        CommandBuffer cmd = _buffer.BeginSingleTimeCommands();
        ImageMemoryBarrier toGeneral = ImageBarrier(0, AccessFlags.TransferWriteBit) with { OldLayout = ImageLayout.Undefined };
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, &toGeneral);
        ClearColorValue zero = new(0f, 0f, 0f, 0f);
        ImageSubresourceRange all = new(ImageAspectFlags.ColorBit, 0, 1, 0, Layers);
        vk.CmdClearColorImage(cmd, Image, ImageLayout.General, &zero, 1, &all);
        ImageMemoryBarrier done = ImageBarrier(AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit,
            0, 0, null, 0, null, 1, &done);
        _buffer.EndSingleTimeCommands(cmd);
    }

    private ImageView CreateView(Format format)
    {
        ImageViewCreateInfo view = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = Image,
            ViewType = ImageViewType.Type2DArray,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, Layers)
        };
        if (_vulkan.Vk.CreateImageView(_vulkan.Device, &view, null, out ImageView imageView) != Result.Success)
            throw new Exception("[BodyDamageTextures] Failed to create an image view.");
        return imageView;
    }

    private ImageMemoryBarrier ImageBarrier(AccessFlags src, AccessFlags dst) => new()
    {
        SType = StructureType.ImageMemoryBarrier,
        SrcAccessMask = src,
        DstAccessMask = dst,
        OldLayout = ImageLayout.General,
        NewLayout = ImageLayout.General,
        SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
        DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
        Image = Image,
        SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, Layers)
    };

    private void CreatePipeline()
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        _setLayout = FoxPipelineFactory.CreateDescriptorSetLayout(vk, device,
            FoxPipelineFactory.Binding(0, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(1, DescriptorType.StorageImage, ShaderStageFlags.ComputeBit),
            FoxPipelineFactory.Binding(2, DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit));

        PushConstantRange range = new() { StageFlags = ShaderStageFlags.ComputeBit, Offset = 0, Size = (uint)sizeof(MergePush) };
        DescriptorSetLayout layout = _setLayout;
        PipelineLayoutCreateInfo info = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &layout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &range
        };
        if (vk.CreatePipelineLayout(device, &info, null, out _pipelineLayout) != Result.Success)
            throw new Exception("[BodyDamageTextures] Failed to create the pipeline layout.");

        using (var compiler = new RuntimeShaderCompiler())
        {
            byte[] spirv = compiler.LoadShaderFromFile("Assets/Shaders/body_damage_merge.comp", ShaderKind.ComputeShader);
            fixed (byte* code = spirv)
            {
                ShaderModuleCreateInfo moduleInfo = new() { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)spirv.Length, PCode = (uint*)code };
                if (vk.CreateShaderModule(device, &moduleInfo, null, out ShaderModule module) != Result.Success)
                    throw new Exception("[BodyDamageTextures] Failed to create the shader module.");
                byte* entry = (byte*)Marshal.StringToHGlobalAnsi("main");
                ComputePipelineCreateInfo pipelineInfo = new()
                {
                    SType = StructureType.ComputePipelineCreateInfo,
                    Stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = entry },
                    Layout = _pipelineLayout
                };
                Result result = vk.CreateComputePipelines(device, _vulkan.PipelineCache, 1, &pipelineInfo, null, out _pipeline);
                Marshal.FreeHGlobal((IntPtr)entry);
                vk.DestroyShaderModule(device, module, null);
                if (result != Result.Success) throw new Exception("[BodyDamageTextures] Failed to create the compute pipeline.");
            }
        }

        DescriptorPoolSize* sizes = stackalloc DescriptorPoolSize[2];
        sizes[0] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = 2 };
        sizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageImage, DescriptorCount = 1 };
        DescriptorPoolCreateInfo poolInfo = new() { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 2, PPoolSizes = sizes };
        if (vk.CreateDescriptorPool(device, &poolInfo, null, out _pool) != Result.Success) throw new Exception("[BodyDamageTextures] Failed to create the descriptor pool.");
        DescriptorSetAllocateInfo allocInfo = new() { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pool, DescriptorSetCount = 1, PSetLayouts = &layout };
        if (vk.AllocateDescriptorSets(device, &allocInfo, out _set) != Result.Success) throw new Exception("[BodyDamageTextures] Failed to allocate the descriptor set.");

        DescriptorBufferInfo staging = new() { Buffer = Staging.Handle, Offset = 0, Range = Vk.WholeSize };
        DescriptorBufferInfo overflow = new() { Buffer = Overflow.Handle, Offset = 0, Range = Vk.WholeSize };
        DescriptorImageInfo image = new() { ImageView = StorageView, ImageLayout = ImageLayout.General };
        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[3];
        writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &staging };
        writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &image };
        writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = _set, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &overflow };
        vk.UpdateDescriptorSets(device, 3, writes, 0, null);
    }

    // =========================================================================================================
    // Layers
    // =========================================================================================================

    /// <summary>The body's layer for this frame's instance data, or 0 when it has none (yet).</summary>
    public uint LayerOf(Entity entity)
        => _byEntity.Count != 0 && _byEntity.TryGetValue(entity, out var layer) && layer.Resident ? (uint)layer.Index : 0u;

    /// <summary>The body's layer index whether or not it has been uploaded yet, or 0 when it has none.</summary>
    public int IndexOf(Entity entity) => _byEntity.TryGetValue(entity, out var layer) ? layer.Index : 0;

    /// <summary>The body holding <paramref name="layer"/>, or <see cref="Entity.Null"/>.</summary>
    public Entity OwnerOf(int layer) => (uint)layer < Layers && layer != 0 ? _layers[layer].Owner : Entity.Null;

    /// <summary>A layer was wiped: given to another body, or given back. Anything kept per layer (the running blood) resets.</summary>
    public event Action<int>? LayerReset;

    /// <summary>True when <paramref name="entity"/> holds a layer.</summary>
    public bool Has(Entity entity) => _byEntity.ContainsKey(entity);

    /// <summary>
    /// The body's CPU pixels (RGBA8, row-major, <see cref="Size"/> x <see cref="Size"/>, row 0 at UV0 v = 0), creating a
    /// blank layer the first time. R and G are the body's damage and dirt; B and A hold fluid still to be added on the
    /// GPU (amount and type), not the fluid on the skin. Call <see cref="MarkDirty"/> with the texels you changed.
    /// </summary>
    public Span<byte> Acquire(Entity entity)
    {
        if (!_byEntity.TryGetValue(entity, out var layer))
        {
            layer = FreeLayer() ?? OldestLayer();
            if (layer.Owner != Entity.Null) _byEntity.Remove(layer.Owner); // evicted: the body painted longest ago loses its marks
            Array.Clear(layer.Pixels);
            layer.Owner = entity;
            layer.Resident = false;
            layer.SetFluid = true; // whatever fluid the last owner left goes too
            layer.MarkAll();
            _byEntity[entity] = layer;
            LayerReset?.Invoke(layer.Index);
        }
        layer.LastPainted = ++_paintCounter;
        return layer.Pixels;
    }

    /// <summary>Read-only view of a body's pixels, or empty when it has no layer.</summary>
    public ReadOnlySpan<byte> Pixels(Entity entity) => _byEntity.TryGetValue(entity, out var layer) ? layer.Pixels : ReadOnlySpan<byte>.Empty;

    /// <summary>Queues texels [x0, x1) x [y0, y1) of the body's layer for upload.</summary>
    public void MarkDirty(Entity entity, int x0, int y0, int x1, int y1)
    {
        if (!_byEntity.TryGetValue(entity, out var layer)) return;
        x0 = Math.Clamp(x0, 0, Size); x1 = Math.Clamp(x1, 0, Size);
        y0 = Math.Clamp(y0, 0, Size); y1 = Math.Clamp(y1, 0, Size);
        if (x0 >= x1 || y0 >= y1) return;
        if (!layer.Dirty) { layer.X0 = x0; layer.Y0 = y0; layer.X1 = x1; layer.Y1 = y1; return; }
        layer.X0 = Math.Min(layer.X0, x0); layer.Y0 = Math.Min(layer.Y0, y0);
        layer.X1 = Math.Max(layer.X1, x1); layer.Y1 = Math.Max(layer.Y1, y1);
    }

    /// <summary>
    /// The whole layer's fluid becomes what the CPU pixels' B and A hold on the next upload (instead of being added to):
    /// a body washed clean (0) or soaked through.
    /// </summary>
    public void SetFluidOnUpload(Entity entity)
    {
        if (!_byEntity.TryGetValue(entity, out var layer)) return;
        layer.SetFluid = true;
        layer.MarkAll();
    }

    /// <summary>Replaces the GPU's bottom coating (G) with CPU values on the next upload.</summary>
    public void SetBottomOnUpload(Entity entity)
    {
        if (!_byEntity.TryGetValue(entity, out var layer)) return;
        layer.SetBottom = true;
        layer.MarkAll();
    }

    /// <summary>Marks pending fluid strokes on this layer to wash away conflicting coatings on upload (immersion).</summary>
    public void MarkWashOnUpload(Entity entity)
    {
        if (!_byEntity.TryGetValue(entity, out var layer)) return;
        layer.WashFluid = true;
    }

    /// <summary>All currently resident layer indices (1..MaxBodies), for GPU drying/evaporation passes.</summary>
    public void CopyResidentLayers(List<int> dst)
    {
        dst.Clear();
        foreach (var layer in _byEntity.Values)
            if (layer.Resident) dst.Add(layer.Index);
    }

    /// <summary>Wipes a body's damage texture and gives its layer back.</summary>
    public void Release(Entity entity)
    {
        if (!_byEntity.Remove(entity, out var layer)) return;
        LayerReset?.Invoke(layer.Index);
        layer.Owner = Entity.Null;
        layer.Resident = false;
        layer.ClearDirty();
    }

    /// <summary>Gives every layer back.</summary>
    public void ReleaseAll()
    {
        foreach (var entity in _byEntity.Keys.ToList()) Release(entity);
    }

    // =========================================================================================================
    // Upload
    // =========================================================================================================

    private readonly List<(int Layer, byte Fluid, uint Units)> _overflow = new();

    /// <summary>
    /// Fluid that did not fit on the skin since the last call: its layer, its type and how much (units of
    /// <see cref="FluidFull"/> a texel). It comes back a frame or two after it was painted.
    /// </summary>
    public List<(int Layer, byte Fluid, uint Units)> TakeFluidOverflow()
    {
        var list = new List<(int, byte, uint)>(_overflow);
        _overflow.Clear();
        return list;
    }

    /// <summary>
    /// Merges the dirty rectangles into the texture array (at most <see cref="MaxUploadBytesPerFrame"/>; the rest waits
    /// a frame): R and G replace the GPU's, the fluid in B and A is added to the GPU's. Must be recorded outside a
    /// rendering pass, before the blood flow and the g-buffer pass. The frame's fence must already have been waited on,
    /// so its staging and overflow regions are free.
    /// </summary>
    public void RecordUploads(CommandBuffer cmd, uint frameIndex)
    {
        LastUploadBytes = 0;
        if (!_initialized) return;
        uint region = frameIndex % FrameRegionCount;

        // What this region's last merge could not fit (its fence is done).
        var counters = Overflow.GetMappedSpan<uint>().Slice((int)region * Layers * FluidTypes, Layers * FluidTypes);
        for (int i = 0; i < counters.Length; i++)
        {
            if (counters[i] == 0) continue;
            _overflow.Add((i / FluidTypes, (byte)(i % FluidTypes), counters[i]));
            OverflowUnits += counters[i];
            counters[i] = 0;
        }

        if ((++_frameCounter & 63) == 0) ReleaseDeadBodies();
        if (_byEntity.Count == 0) return;

        int regionBase = (int)region * MaxUploadBytesPerFrame;
        Span<byte> staging = Staging.GetMappedSpan<byte>().Slice(regionBase, MaxUploadBytesPerFrame);

        int count = 0;
        MergePush* pushes = stackalloc MergePush[MaxBodies];
        Layer?[] uploaded = new Layer?[MaxBodies];
        int used = 0;

        foreach (var layer in _byEntity.Values)
        {
            if (!layer.Dirty) continue;
            int w = layer.X1 - layer.X0, h = layer.Y1 - layer.Y0;
            int bytes = w * h * 4;
            if (used + bytes > MaxUploadBytesPerFrame) continue; // next frame

            int rowBytes = w * 4;
            for (int y = 0; y < h; y++)
            {
                var row = layer.Pixels.AsSpan(((layer.Y0 + y) * Size + layer.X0) * 4, rowBytes);
                row.CopyTo(staging.Slice(used + y * rowBytes, rowBytes));
                // The pending fluid/coating delta is on its way: clear CPU B and A (and explicit bottom-typed G) so next paint starts clean.
                for (int x = 0; x < rowBytes; x += 4)
                {
                    if ((row[x + ChannelFluidType] >> 4) != 0) row[x + ChannelDirt] = 0;
                    row[x + ChannelFluid] = 0;
                    row[x + ChannelFluidType] = 0;
                }
            }

            uint flags = (layer.SetFluid ? 1u : 0u) | (layer.SetBottom ? 2u : 0u) | (layer.WashFluid ? 4u : 0u);
            pushes[count] = new MergePush
            {
                Layer = (uint)layer.Index,
                X0 = (uint)layer.X0,
                Y0 = (uint)layer.Y0,
                Width = (uint)w,
                Height = (uint)h,
                StagingOffset = (uint)((regionBase + used) / 4),
                Flags = flags,
                OverflowBase = (region * Layers + (uint)layer.Index) * FluidTypes
            };
            uploaded[count] = layer;
            used += bytes;
            count++;
        }

        if (count == 0) return;

        var vk = _vulkan.Vk;
        // The previous frames' fragment shaders and blood flow are done with the texels; this frame's blood flow and
        // g-buffer pass wait for the merge.
        MemoryBarrier before = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit };
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit, 0, 1, &before, 0, null, 0, null);
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _pipeline);
        DescriptorSet set = _set;
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _pipelineLayout, 0, 1, &set, 0, null);
        for (int i = 0; i < count; i++)
        {
            MergePush push = pushes[i];
            vk.CmdPushConstants(cmd, _pipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(MergePush), &push);
            vk.CmdDispatch(cmd, (push.Width + 7) / 8, (push.Height + 7) / 8, 1);
        }
        MemoryBarrier after = new() { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit | AccessFlags.HostReadBit };
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.HostBit,
            0, 1, &after, 0, null, 0, null);

        for (int i = 0; i < count; i++)
        {
            uploaded[i]!.ClearDirty();
            uploaded[i]!.Resident = true;
            uploaded[i]!.SetFluid = false;
            uploaded[i]!.SetBottom = false;
            uploaded[i]!.WashFluid = false;
        }
        LastUploadBytes = used;
    }

    /// <summary>
    /// Reads one layer back as it is on the GPU (blocking: waits for the device; tests and debug only), RGBA8 like
    /// <see cref="Acquire"/>'s pixels but with the fluid on the skin in B and A.
    /// </summary>
    public byte[] ReadLayer(int layer)
    {
        var result = new byte[BytesPerLayer];
        if (!_initialized || (uint)layer >= Layers) return result;
        var vk = _vulkan.Vk;
        vk.DeviceWaitIdle(_vulkan.Device);
        using var readback = _buffer.CreateBuffer(BytesPerLayer, BufferUsageFlags.TransferDstBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        CommandBuffer cmd = _buffer.BeginSingleTimeCommands();
        ImageMemoryBarrier toRead = ImageBarrier(AccessFlags.ShaderWriteBit | AccessFlags.ShaderReadBit, AccessFlags.TransferReadBit);
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.AllCommandsBit, PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, &toRead);
        BufferImageCopy copy = new()
        {
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, (uint)layer, 1),
            ImageExtent = new Extent3D(Size, Size, 1)
        };
        vk.CmdCopyImageToBuffer(cmd, Image, ImageLayout.General, readback.Handle, 1, &copy);
        ImageMemoryBarrier back = ImageBarrier(AccessFlags.TransferReadBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.AllCommandsBit, 0, 0, null, 0, null, 1, &back);
        _buffer.EndSingleTimeCommands(cmd);
        readback.GetMappedSpan<byte>().Slice(0, BytesPerLayer).CopyTo(result);
        return result;
    }

    private Layer? FreeLayer()
    {
        for (int i = 1; i <= MaxBodies; i++)
            if (_layers[i].Owner == Entity.Null) return _layers[i];
        return null;
    }

    private Layer OldestLayer()
    {
        Layer oldest = _layers[1];
        for (int i = 2; i <= MaxBodies; i++)
            if (_layers[i].LastPainted < oldest.LastPainted) oldest = _layers[i];
        return oldest;
    }

    private void ReleaseDeadBodies()
    {
        List<Entity>? dead = null;
        foreach (var entity in _byEntity.Keys)
            if (!entity.IsAlive()) (dead ??= new()).Add(entity);
        if (dead != null)
            foreach (var entity in dead) Release(entity);
    }

    public void Dispose()
    {
        if (!_initialized) return;
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;
        vk.DestroyPipeline(device, _pipeline, null);
        vk.DestroyPipelineLayout(device, _pipelineLayout, null);
        vk.DestroyDescriptorPool(device, _pool, null);
        vk.DestroyDescriptorSetLayout(device, _setLayout, null);
        vk.DestroySampler(device, Sampler, null);
        vk.DestroyImageView(device, StorageView, null);
        vk.DestroyImageView(device, ImageView, null);
        vk.DestroyImage(device, Image, null);
        vk.FreeMemory(device, _memory, null);
        Staging.Dispose();
        Overflow.Dispose();
        _initialized = false;
    }
}
