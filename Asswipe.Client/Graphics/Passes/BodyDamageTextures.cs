using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

/// <summary>
/// Per-body damage textures: one 512x512 RGBA8 layer per body that has been hit (R damage, G dirt, B water, A blood),
/// sampled on the mesh's UV0 in the g-buffer pass.
/// <para>
/// All layers live in ONE texture array bound once per frame (g-buffer set 2, binding 3), and each instance carries its
/// layer index in <c>InstanceData.DamageLayer</c>. So bodies that were hit still share the same instanced draw call as
/// every other copy of the mesh: there is no per-body descriptor set and no batch split. Layer 0 is kept blank and means
/// "no damage texture" (the shader skips the read).
/// </para>
/// <para>
/// A layer is handed out the first time a body is painted (<see cref="Acquire"/>). The CPU keeps each layer's pixels;
/// painting marks a dirty rectangle, and <see cref="RecordUploads"/> copies only those rectangles to the GPU before the
/// g-buffer pass. When every layer is in use, the body painted longest ago gives its layer up (its marks disappear).
/// Layers of despawned bodies are freed.
/// </para>
/// </summary>
public sealed class BodyDamageTextures : EngineClass, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    [Dependency] private VulkanTextureManager _texture = default!;

    /// <summary>Width and height of one body's damage texture.</summary>
    public const int Size = 512;

    /// <summary>Bodies that can carry a damage texture at once (array layers 1..MaxBodies; 33 MB of VRAM in all).</summary>
    public const int MaxBodies = 32;

    public const int BytesPerLayer = Size * Size * 4;

    /// <summary>Staging bytes one frame may upload (four whole layers). Larger backlogs finish over the next frames.</summary>
    public const int MaxUploadBytesPerFrame = 4 * BytesPerLayer;

    public const int ChannelDamage = 0, ChannelDirt = 1, ChannelWater = 2, ChannelBlood = 3;

    private sealed class Layer
    {
        public readonly int Index;
        public readonly byte[] Pixels = new byte[BytesPerLayer];
        public Entity Owner = Entity.Null;
        public ulong LastPainted;
        /// <summary>False until the cleared layer reached the GPU once; the body draws without it until then.</summary>
        public bool Resident;
        // Dirty rectangle in texels, max exclusive. Empty when x0 >= x1.
        public int X0, Y0, X1, Y1;

        public Layer(int index) => Index = index;
        public bool Dirty => X0 < X1 && Y0 < Y1;
        public void MarkAll() { X0 = 0; Y0 = 0; X1 = Size; Y1 = Size; }
        public void ClearDirty() { X0 = Y0 = X1 = Y1 = 0; }
    }

    private readonly Layer[] _layers = new Layer[MaxBodies + 1]; // [0] unused (the blank layer)
    private readonly Dictionary<Entity, Layer> _byEntity = new();
    private ulong _paintCounter;
    private uint _frameCounter;

    public uint TextureId { get; private set; }
    public VulkanTextureAsset Texture { get; private set; } = null!;
    public VulkanBuffer Staging { get; private set; } = null!;
    public uint FrameRegionCount { get; private set; } = 1;

    /// <summary>Bodies holding a layer right now.</summary>
    public int ActiveBodies => _byEntity.Count;

    /// <summary>Bytes copied by the last <see cref="RecordUploads"/>.</summary>
    public int LastUploadBytes { get; private set; }

    public void Initialize(uint framesInFlight = 2)
    {
        FrameRegionCount = Math.Max(1u, framesInFlight);

        var blank = new byte[BytesPerLayer];
        var layers = new byte[MaxBodies + 1][];
        for (int i = 0; i < layers.Length; i++) layers[i] = blank;
        TextureId = _texture.CreateTextureArray(layers, Size, Size, Format.R8G8B8A8Unorm);
        Texture = _texture.GetTexture(TextureId)!;

        for (int i = 1; i <= MaxBodies; i++) _layers[i] = new Layer(i);

        Staging = _buffer.CreateBuffer(
            size: FrameRegionCount * (ulong)MaxUploadBytesPerFrame,
            usage: BufferUsageFlags.TransferSrcBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
    }

    /// <summary>The body's layer for this frame's instance data, or 0 when it has none (yet).</summary>
    public uint LayerOf(Entity entity)
        => _byEntity.Count != 0 && _byEntity.TryGetValue(entity, out var layer) && layer.Resident ? (uint)layer.Index : 0u;

    /// <summary>The body's layer index whether or not it has been uploaded yet, or 0 when it has none.</summary>
    public int IndexOf(Entity entity) => _byEntity.TryGetValue(entity, out var layer) ? layer.Index : 0;

    /// <summary>A layer was wiped: given to another body, or given back. Anything kept per layer (the running blood) resets.</summary>
    public event Action<int>? LayerReset;

    /// <summary>True when <paramref name="entity"/> holds a layer.</summary>
    public bool Has(Entity entity) => _byEntity.ContainsKey(entity);

    /// <summary>
    /// The body's CPU pixels (RGBA8, row-major, <see cref="Size"/> x <see cref="Size"/>, row 0 at UV0 v = 0), creating a
    /// blank layer the first time. Call <see cref="MarkDirty"/> with the texels you changed.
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

    /// <summary>
    /// Copies the dirty rectangles to the texture array (at most <see cref="MaxUploadBytesPerFrame"/>; the rest waits a
    /// frame). Must be recorded outside a rendering pass, before the g-buffer pass that samples the array. The frame's
    /// fence must already have been waited on, so its staging region is free.
    /// </summary>
    public unsafe void RecordUploads(CommandBuffer cmd, uint frameIndex)
    {
        LastUploadBytes = 0;
        if (Staging == null) return;

        if ((++_frameCounter & 63) == 0) ReleaseDeadBodies();
        if (_byEntity.Count == 0) return;

        int regionBase = (int)(frameIndex % FrameRegionCount) * MaxUploadBytesPerFrame;
        Span<byte> staging = Staging.GetMappedSpan<byte>().Slice(regionBase, MaxUploadBytesPerFrame);

        int count = 0;
        BufferImageCopy* copies = stackalloc BufferImageCopy[MaxBodies];
        ImageMemoryBarrier* toTransfer = stackalloc ImageMemoryBarrier[MaxBodies];
        ImageMemoryBarrier* toShader = stackalloc ImageMemoryBarrier[MaxBodies];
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
                layer.Pixels.AsSpan(((layer.Y0 + y) * Size + layer.X0) * 4, rowBytes).CopyTo(staging.Slice(used + y * rowBytes, rowBytes));

            var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, (uint)layer.Index, 1);
            toTransfer[count] = new ImageMemoryBarrier
            {
                SType = StructureType.ImageMemoryBarrier,
                SrcAccessMask = AccessFlags.ShaderReadBit,
                DstAccessMask = AccessFlags.TransferWriteBit,
                OldLayout = ImageLayout.ShaderReadOnlyOptimal,
                NewLayout = ImageLayout.TransferDstOptimal,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = Texture.Image,
                SubresourceRange = range
            };
            toShader[count] = toTransfer[count] with
            {
                SrcAccessMask = AccessFlags.TransferWriteBit,
                DstAccessMask = AccessFlags.ShaderReadBit,
                OldLayout = ImageLayout.TransferDstOptimal,
                NewLayout = ImageLayout.ShaderReadOnlyOptimal
            };
            copies[count] = new BufferImageCopy
            {
                BufferOffset = (ulong)(regionBase + used),
                BufferRowLength = 0, // tightly packed rows of the rectangle
                BufferImageHeight = 0,
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, (uint)layer.Index, 1),
                ImageOffset = new Offset3D(layer.X0, layer.Y0, 0),
                ImageExtent = new Extent3D((uint)w, (uint)h, 1)
            };
            uploaded[count] = layer;
            used += bytes;
            count++;
        }

        if (count == 0) return;

        var vk = _vulkan.Vk;
        // The previous frames' fragment shaders read these layers; the copy waits for them, and this frame's g-buffer
        // pass waits for the copy.
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.FragmentShaderBit, PipelineStageFlags.TransferBit, 0, 0, null, 0, null, (uint)count, toTransfer);
        for (int i = 0; i < count; i++)
            vk.CmdCopyBufferToImage(cmd, Staging.Handle, Texture.Image, ImageLayout.TransferDstOptimal, 1, &copies[i]);
        vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit, 0, 0, null, 0, null, (uint)count, toShader);

        for (int i = 0; i < count; i++)
        {
            uploaded[i]!.ClearDirty();
            uploaded[i]!.Resident = true;
        }
        LastUploadBytes = used;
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
        Staging?.Dispose();
        // The array itself is a registered texture: VulkanTextureManager disposes it.
    }
}
