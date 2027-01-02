using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Passes;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using FontStashSharp;
using FontStashSharp.Interfaces;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Graphics.UI;

/// <summary>
/// Immediate-mode quad batcher for widgets, flat over the picture or on panels in the world (<see cref="BeginPanel"/>), drawn with the "ui" ShaderPrototype pipeline
/// on top of the swapchain image after the scene has been lit.
///
/// Per frame: widget systems call <see cref="BeginFrame"/>, <see cref="DrawRect"/> and <see cref="DrawText"/>
/// (FontStashSharp emits glyph quads through <see cref="IFontStashRenderer2.DrawQuad"/>), then <see cref="Render"/>
/// uploads dirty atlas pages, copies vertices and records one dynamic-rendering scope with a draw per
/// texture batch (see <see cref="UiBatchList{TTexture}"/>); clipping is per vertex, flat shapes join any batch.
/// </summary>
public sealed unsafe class UiRenderer : EngineClass, IFontStashRenderer2, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffers = default!;
    [Dependency] private VulkanPipelineManager _pipelines = default!;
    [Dependency] private DeferredRenderPass _deferred = default!;

    public const string PipelineId = "ui", PanelPipelineId = "uiPanel", ScenePipelineId = "uiScene";
    public const string DescriptorLayoutId = "uiTexture";
    public const int MaxQuads = 16384;

    public VulkanUiTextureManager TextureManager { get; }
    public UiTexture WhiteTexture { get; }

    ITexture2DManager IFontStashRenderer2.TextureManager => TextureManager;

    private readonly UiVertex[] _vertices = new UiVertex[MaxQuads * 4];
    private readonly UiBatchList<UiTexture> _batches = new();
    /// <summary>The panels in the world: where each is, and its first batch.</summary>
    private readonly List<(Matrix4x4 Place, int FirstBatch)> _panels = new();
    private int _firstFlatBatch;
    private bool _onPanel;
    /// <summary>A frame was begun and not drawn yet; what is drawn now goes into the lit scene.</summary>
    private bool _begun, _inScene;
    private int _quadCount;
    private bool _warnedOverflow;
    private bool _warnedMissingPipeline;

    private readonly VulkanBuffer[] _vertexBuffers;
    private readonly VulkanBuffer _indexBuffer;
    private readonly Sampler _sampler;
    private readonly DescriptorSetLayout _ownedLayout;
    private readonly bool _linearizeColors;

    /// <summary>What is drawn on now: the picture, or a panel's canvas.</summary>
    private Vector2 _screenSize, _pictureSize;
    /// <summary>Current clip, pixel-aligned (x0, y0, x1, y1). Written into every vertex; the fragment shader discards outside it.</summary>
    private Vector4 _clip;
    private bool _clipEmpty;
    private bool _disposed;

    public UiRenderer()
    {
        uint framesInFlight = _vulkan.PrimaryTarget.Swapchain.MaxFramesInFlight;

        // Descriptor layout comes from the 'uiTexture' DescriptorSetPrototype; fall back to an owned one.
        if (!_pipelines.DescriptorSetLayouts.TryGetValue(DescriptorLayoutId, out var layout))
        {
            LogWarning($"DescriptorSetPrototype '{DescriptorLayoutId}' not found; creating a fallback layout.");
            _ownedLayout = FoxPipelineFactory.CreateDescriptorSetLayout(_vulkan.Vk, _vulkan.Device,
                FoxPipelineFactory.Binding(0, DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit));
            layout = _ownedLayout;
        }

        SamplerCreateInfo samplerInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MaxLod = 0f
        };

        if (_vulkan.Vk.CreateSampler(_vulkan.Device, &samplerInfo, null, out var sampler) != Result.Success)
            throw new Exception("[UiRenderer] Failed to create sampler.");
        _sampler = sampler;

        TextureManager = new VulkanUiTextureManager(_vulkan, _buffers, layout, _sampler, framesInFlight);
        WhiteTexture = TextureManager.Create(1, 1, stackalloc byte[] { 255, 255, 255, 255 });

        // Per-frame host-visible vertex buffers + one static quad index buffer
        ulong vertexBytes = (ulong)(_vertices.Length * sizeof(UiVertex));
        _vertexBuffers = new VulkanBuffer[framesInFlight];
        for (int i = 0; i < framesInFlight; i++)
            _vertexBuffers[i] = _buffers.CreateBuffer(vertexBytes, BufferUsageFlags.VertexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        _indexBuffer = _buffers.CreateBuffer((ulong)(MaxQuads * 6 * sizeof(uint)), BufferUsageFlags.IndexBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        var indices = _indexBuffer.GetMappedSpan<uint>();
        for (uint q = 0; q < MaxQuads; q++)
        {
            int i = (int)q * 6;
            uint v = q * 4; // TL, TR, BL, BR
            indices[i + 0] = v + 0;
            indices[i + 1] = v + 1;
            indices[i + 2] = v + 2;
            indices[i + 3] = v + 1;
            indices[i + 4] = v + 3;
            indices[i + 5] = v + 2;
        }

        // An *_SRGB swapchain expects linear values; widget colours are authored in sRGB.
        _linearizeColors = _vulkan.PrimaryTarget.Swapchain.ImageFormat.ToString().Contains("Srgb", StringComparison.OrdinalIgnoreCase);
    }

    // =========================================================================
    // FRAME BUILDING
    // =========================================================================

    /// <summary>Starts a frame, or goes on with the one <see cref="BeginScene"/> started.</summary>
    public void BeginFrame(Vector2 screenSize)
    {
        _screenSize = _pictureSize = screenSize;
        if (_begun)
        {
            ResetClip();
            return;
        }
        _begun = true;
        _quadCount = _firstFlatBatch = 0;
        _onPanel = false;
        _panels.Clear();
        _batches.Clear();
        ResetClip();
    }

    /// <summary>Starts a frame with the panels that are part of the lit scene, up to <see cref="RenderScene"/>.</summary>
    public void BeginScene(Vector2 screenSize)
    {
        _begun = false;
        BeginFrame(screenSize);
        _inScene = true;
    }

    /// <summary>
    /// What is drawn from here on lies on a panel in the world, in pixels of its canvas, and hides behind what is in front of
    /// it. All panels come before anything flat.
    /// </summary>
    /// <param name="place">Turns canvas pixels (x, y, 0, 1) into clip space.</param>
    public void BeginPanel(in Matrix4x4 place, Vector2 pixels)
    {
        _panels.Add((place, _batches.Break()));
        _onPanel = true;
        _screenSize = pixels;
        ResetClip();
    }

    /// <summary>What is drawn from here on is flat over the picture.</summary>
    public void EndPanels()
    {
        if (!_onPanel) return;
        _onPanel = false;
        _firstFlatBatch = _batches.Break();
        _screenSize = _pictureSize;
        ResetClip();
    }

    /// <summary>Clip subsequent draws to a rect (x, y, width, height) in framebuffer pixels.</summary>
    public void SetClip(Vector4 rect)
    {
        float x0 = Math.Clamp(rect.X, 0f, _screenSize.X);
        float y0 = Math.Clamp(rect.Y, 0f, _screenSize.Y);
        float x1 = Math.Clamp(rect.X + rect.Z, 0f, _screenSize.X);
        float y1 = Math.Clamp(rect.Y + rect.W, 0f, _screenSize.Y);

        x0 = MathF.Floor(x0); y0 = MathF.Floor(y0); x1 = MathF.Ceiling(x1); y1 = MathF.Ceiling(y1);
        _clip = new Vector4(x0, y0, x1, y1);
        _clipEmpty = x1 <= x0 || y1 <= y0;
    }

    public void ResetClip() => SetClip(new Vector4(0, 0, _screenSize.X, _screenSize.Y));

    /// <summary>Filled, optionally rounded and bordered rectangle. Colours are sRGB 0..1.</summary>
    public void DrawRect(Vector2 position, Vector2 size, Vector4 color, float cornerRadius = 0f, float borderThickness = 0f, Vector4 borderColor = default)
    {
        if (size.X <= 0f || size.Y <= 0f) return;
        if (color.W <= 0f && (borderThickness <= 0f || borderColor.W <= 0f)) return;
        if (!TryAllocateQuad(null, out int baseVertex)) return;

        Vector2 half = size * 0.5f;
        Vector4 linColor = ToLinear(color);
        Vector4 linBorder = borderThickness > 0f ? ToLinear(borderColor) : default;
        Vector4 shapeParams = new(cornerRadius, borderThickness, UiVertex.ModeShape, 0f);

        WriteVertex(baseVertex + 0, position, Vector2.Zero, linColor, linBorder, new Vector4(-half.X, -half.Y, half.X, half.Y), shapeParams);
        WriteVertex(baseVertex + 1, position + new Vector2(size.X, 0), Vector2.Zero, linColor, linBorder, new Vector4(half.X, -half.Y, half.X, half.Y), shapeParams);
        WriteVertex(baseVertex + 2, position + new Vector2(0, size.Y), Vector2.Zero, linColor, linBorder, new Vector4(-half.X, half.Y, half.X, half.Y), shapeParams);
        WriteVertex(baseVertex + 3, position + size, Vector2.Zero, linColor, linBorder, new Vector4(half.X, half.Y, half.X, half.Y), shapeParams);
    }

    /// <summary>Whether the target is sRGB, so texels handed to it are read as linear.</summary>
    public bool LinearizesColors => _linearizeColors;

    /// <summary>A part of a texture, straight alpha, stretched over a rectangle.</summary>
    public void DrawImage(UiTexture texture, Vector2 position, Vector2 size, Vector2 uv0, Vector2 uv1)
    {
        if (size.X <= 0f || size.Y <= 0f || !TryAllocateQuad(texture, out int baseVertex)) return;
        Vector4 shapeParams = new(0f, 0f, UiVertex.ModeTextured, 0f);
        WriteVertex(baseVertex + 0, position, uv0, Vector4.One, default, default, shapeParams);
        WriteVertex(baseVertex + 1, position + new Vector2(size.X, 0), new Vector2(uv1.X, uv0.Y), Vector4.One, default, default, shapeParams);
        WriteVertex(baseVertex + 2, position + new Vector2(0, size.Y), new Vector2(uv0.X, uv1.Y), Vector4.One, default, default, shapeParams);
        WriteVertex(baseVertex + 3, position + size, uv1, Vector4.One, default, default, shapeParams);
    }

    /// <summary>
    /// Anti-aliased line of <paramref name="thickness"/> px from <paramref name="a"/> to <paramref name="b"/> with round caps:
    /// a rotated quad through the same rounded-box SDF as <see cref="DrawRect"/>, padded by a pixel so the edge can fade.
    /// </summary>
    public void DrawLine(Vector2 a, Vector2 b, float thickness, Vector4 color)
    {
        if (color.W <= 0f || thickness <= 0f) return;
        Vector2 d = b - a;
        float length = d.Length();
        if (!float.IsFinite(length)) return;
        Vector2 dir = length > 1e-4f ? d / length : Vector2.UnitX;
        Vector2 normal = new(-dir.Y, dir.X);
        float half = thickness * 0.5f;
        // Round caps: the box runs half a thickness past each end, and its corner radius is half the thickness.
        Vector2 halfSize = new(length * 0.5f + half, half);
        const float pad = 1f;
        Vector2 ext = new(halfSize.X + pad, halfSize.Y + pad);
        Vector2 center = (a + b) * 0.5f;
        if (!TryAllocateQuad(null, out int baseVertex)) return;

        Vector4 lin = ToLinear(color);
        Vector4 shapeParams = new(half, 0f, UiVertex.ModeShape, 0f);
        WriteVertex(baseVertex + 0, center - dir * ext.X - normal * ext.Y, Vector2.Zero, lin, default, new Vector4(-ext.X, -ext.Y, halfSize.X, halfSize.Y), shapeParams);
        WriteVertex(baseVertex + 1, center + dir * ext.X - normal * ext.Y, Vector2.Zero, lin, default, new Vector4(ext.X, -ext.Y, halfSize.X, halfSize.Y), shapeParams);
        WriteVertex(baseVertex + 2, center - dir * ext.X + normal * ext.Y, Vector2.Zero, lin, default, new Vector4(-ext.X, ext.Y, halfSize.X, halfSize.Y), shapeParams);
        WriteVertex(baseVertex + 3, center + dir * ext.X + normal * ext.Y, Vector2.Zero, lin, default, new Vector4(ext.X, ext.Y, halfSize.X, halfSize.Y), shapeParams);
    }

    /// <summary>Draws text with a cached FontStashSharp font. Position is the top-left of the text block.</summary>
    public void DrawText(SpriteFontBase font, string text, Vector2 position, Vector4 color)
    {
        if (string.IsNullOrEmpty(text) || color.W <= 0f) return;

        var fsColor = new FSColor(
            (byte)Math.Clamp(color.X * 255f, 0f, 255f),
            (byte)Math.Clamp(color.Y * 255f, 0f, 255f),
            (byte)Math.Clamp(color.Z * 255f, 0f, 255f),
            (byte)Math.Clamp(color.W * 255f, 0f, 255f));

        // Snap to whole pixels so glyphs sample the atlas 1:1.
        font.DrawText(this, text, new Vector2(MathF.Round(position.X), MathF.Round(position.Y)), fsColor);
    }

    /// <summary>FontStashSharp glyph callback.</summary>
    public void DrawQuad(object texture, ref VertexPositionColorTexture topLeft, ref VertexPositionColorTexture topRight,
                         ref VertexPositionColorTexture bottomLeft, ref VertexPositionColorTexture bottomRight)
    {
        if (texture is not UiTexture uiTexture) return;
        if (!TryAllocateQuad(uiTexture, out int baseVertex)) return;

        Vector4 shapeParams = new(0f, 0f, UiVertex.ModeTextured, 0f);
        // All 4 vertices of a FontStashSharp glyph share one uniform colour -> 1 LUT lookup instead of 12 MathF.Pow calls!
        Vector4 linColor = ToLinear(topLeft.Color);
        WriteVertex(baseVertex + 0, new Vector2(topLeft.Position.X, topLeft.Position.Y), topLeft.TextureCoordinate, linColor, default, default, shapeParams);
        WriteVertex(baseVertex + 1, new Vector2(topRight.Position.X, topRight.Position.Y), topRight.TextureCoordinate, linColor, default, default, shapeParams);
        WriteVertex(baseVertex + 2, new Vector2(bottomLeft.Position.X, bottomLeft.Position.Y), bottomLeft.TextureCoordinate, linColor, default, default, shapeParams);
        WriteVertex(baseVertex + 3, new Vector2(bottomRight.Position.X, bottomRight.Position.Y), bottomRight.TextureCoordinate, linColor, default, default, shapeParams);
    }

    private bool TryAllocateQuad(UiTexture? texture, out int baseVertex)
    {
        baseVertex = 0;

        if (_clipEmpty)
            return false;

        if (_quadCount >= MaxQuads)
        {
            if (!_warnedOverflow)
            {
                LogWarning($"UI quad budget ({MaxQuads}) exceeded; extra widgets are not drawn.");
                _warnedOverflow = true;
            }
            return false;
        }

        _batches.Add(texture, _quadCount);

        baseVertex = _quadCount * 4;
        _quadCount++;
        return true;
    }

    private void WriteVertex(int index, Vector2 position, Vector2 uv, Vector4 color, Vector4 borderColor, Vector4 shape, Vector4 shapeParams)
    {
        _vertices[index] = new UiVertex
        {
            Position = position,
            TexCoord = uv,
            Color = color,
            BorderColor = borderColor,
            Shape = shape,
            Params = shapeParams,
            Clip = _clip
        };
    }

    private static readonly float[] SrgbByteLut = BuildSrgbLut();
    private static float[] BuildSrgbLut()
    {
        var lut = new float[256];
        for (int i = 0; i < 256; i++)
        {
            float c = i / 255f;
            lut[i] = c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        }
        return lut;
    }

    private Vector4 ToLinear(FSColor color)
    {
        if (!_linearizeColors && !_inScene)
            return new Vector4(color.R * (1f / 255f), color.G * (1f / 255f), color.B * (1f / 255f), color.A * (1f / 255f));
        return new Vector4(SrgbByteLut[color.R], SrgbByteLut[color.G], SrgbByteLut[color.B], color.A * (1f / 255f));
    }

    private Vector4 ToLinear(Vector4 srgb)
    {
        if (!_linearizeColors && !_inScene) return srgb;
        return new Vector4(SrgbToLinearFast(srgb.X), SrgbToLinearFast(srgb.Y), SrgbToLinearFast(srgb.Z), srgb.W);
    }

    private static float SrgbToLinearFast(float c)
    {
        if (c <= 0f) return 0f;
        if (c >= 1f) return 1f;
        return SrgbByteLut[(int)(c * 255f + 0.5f)];
    }

    // =========================================================================
    // RECORDING
    // =========================================================================

    /// <summary>
    /// Records atlas uploads and the UI pass into <paramref name="cmd"/>. Expects the current swapchain image
    /// in PresentSrcKhr (as left by the deferred lighting pass) and leaves it there.
    /// </summary>
    public void Render(CommandBuffer cmd, VulkanSwapchain swapchain)
    {
        _begun = false;
        if (_quadCount == 0) return;

        if (!_pipelines.TryGetPipeline(PipelineId, out var pipeline))
        {
            if (!_warnedMissingPipeline)
            {
                LogError($"Pipeline '{PipelineId}' is not registered (missing Assets/Prototypes/Shaders/Ui.yml?). Widgets will not render.");
                _warnedMissingPipeline = true;
            }
            return;
        }

        var vk = _vulkan.Vk;
        uint frame = swapchain.CurrentFrame;

        // 1. Glyphs and vertices
        var vertexBuffer = Upload(cmd, frame);

        // 2. Swapchain image: lighting output -> colour attachment (load existing contents)
        Image image = swapchain.SwapchainImages[swapchain.ImageIndex];
        TransitionSwapchainImage(cmd, image, ImageLayout.PresentSrcKhr, ImageLayout.ColorAttachmentOptimal);

        var target = swapchain.SwapchainImageViews[swapchain.ImageIndex];
        if (_panels.Count > 0 && _pipelines.TryGetPipeline(PanelPipelineId, out var onPanels)) RenderPanels(cmd, target, swapchain.Extent, onPanels, vertexBuffer);
        if (_firstFlatBatch < _batches.Batches.Count) RenderFlat(cmd, target, swapchain.Extent, pipeline, vertexBuffer);

        // Restore full-frame scissor for anything recorded later in this command buffer
        Rect2D fullScissor = new() { Extent = swapchain.Extent };
        vk.CmdSetScissor(cmd, 0, 1, &fullScissor);

        TransitionSwapchainImage(cmd, image, ImageLayout.ColorAttachmentOptimal, ImageLayout.PresentSrcKhr);
    }

    /// <summary>
    /// Draws the panels since <see cref="BeginScene"/> into the lit scene, so that the glass, lens and tone passes after it treat
    /// them like everything else there. Expects that picture in the General layout, and leaves it there. Outside any rendering pass.
    /// </summary>
    public void RenderScene(CommandBuffer cmd, uint frame)
    {
        EndPanels();
        _inScene = false;
        if (_panels.Count > 0 && _quadCount > 0 && _pipelines.TryGetPipeline(ScenePipelineId, out var pipeline))
        {
            var vertices = Upload(cmd, frame);
            var lit = _deferred.HdrTarget;
            lit.Move(cmd, ImageLayout.General, ImageLayout.ColorAttachmentOptimal);
            RenderPanels(cmd, lit.ImageView, lit.Extent, pipeline, vertices);
            lit.Move(cmd, ImageLayout.ColorAttachmentOptimal, ImageLayout.General);
        }
        _panels.Clear();
    }

    /// <summary>Hands over new glyphs and all vertices so far. Outside any rendering pass.</summary>
    private Buffer Upload(CommandBuffer cmd, uint frame)
    {
        TextureManager.RecordUploads(cmd, frame);
        var buffer = _vertexBuffers[frame % (uint)_vertexBuffers.Length];
        _vertices.AsSpan(0, _quadCount * 4).CopyTo(buffer.GetMappedSpan<UiVertex>());
        return buffer.Handle;
    }

    /// <summary>The panels in the world, tested against the depth the scene left behind.</summary>
    private void RenderPanels(CommandBuffer cmd, ImageView target, Extent2D extent, VulkanPipelineBuilder pipeline, Buffer vertices)
    {
        MoveDepth(cmd, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.DepthStencilAttachmentOptimal);
        RenderingAttachmentInfo depth = new()
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = _deferred.DepthTarget.ImageView,
            ImageLayout = ImageLayout.DepthStencilAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Load,
            StoreOp = AttachmentStoreOp.Store
        };
        BeginPass(cmd, target, extent, pipeline, vertices, &depth);
        for (int i = 0; i < _panels.Count; i++)
        {
            var (place, first) = _panels[i];
            int end = i + 1 < _panels.Count ? _panels[i + 1].FirstBatch : _firstFlatBatch;
            _vulkan.Vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(Matrix4x4), &place);
            DrawBatches(cmd, pipeline, first, end);
        }
        _vulkan.Vk.CmdEndRendering(cmd);
        MoveDepth(cmd, ImageLayout.DepthStencilAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal);
    }

    private void RenderFlat(CommandBuffer cmd, ImageView target, Extent2D extent, VulkanPipelineBuilder pipeline, Buffer vertices)
    {
        BeginPass(cmd, target, extent, pipeline, vertices, null);
        Vector2 screenSize = new(extent.Width, extent.Height);
        _vulkan.Vk.CmdPushConstants(cmd, pipeline.PipelineLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 0, (uint)sizeof(Vector2), &screenSize);
        DrawBatches(cmd, pipeline, _firstFlatBatch, _batches.Batches.Count);
        _vulkan.Vk.CmdEndRendering(cmd);
    }

    /// <summary>Starts drawing quads over what is in a picture.</summary>
    private void BeginPass(CommandBuffer cmd, ImageView target, Extent2D extent, VulkanPipelineBuilder pipeline, Buffer vb, RenderingAttachmentInfo* depth)
    {
        var vk = _vulkan.Vk;
        RenderingAttachmentInfo colorAttachment = new()
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = target,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Load,
            StoreOp = AttachmentStoreOp.Store
        };

        RenderingInfo renderingInfo = new()
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D { Extent = extent },
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorAttachment,
            PDepthAttachment = depth
        };

        vk.CmdBeginRendering(cmd, &renderingInfo);

        Viewport viewport = new() { Width = extent.Width, Height = extent.Height, MinDepth = 0f, MaxDepth = 1f };
        vk.CmdSetViewport(cmd, 0, 1, &viewport);

        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline.Pipeline);

        ulong offset = 0;
        vk.CmdBindVertexBuffers(cmd, 0, 1, &vb, &offset);
        vk.CmdBindIndexBuffer(cmd, _indexBuffer.Handle, 0, IndexType.Uint32);

        // Clipping is per vertex (UiVertex.Clip), so one full-frame scissor serves every batch.
        Rect2D frameScissor = new() { Extent = extent };
        vk.CmdSetScissor(cmd, 0, 1, &frameScissor);
    }

    private void DrawBatches(CommandBuffer cmd, VulkanPipelineBuilder pipeline, int from, int to)
    {
        var vk = _vulkan.Vk;
        UiTexture? boundTexture = null;
        for (int i = from; i < to; i++)
        {
            var batch = _batches.Batches[i];
            var texture = batch.Texture ?? WhiteTexture; // an all-shapes batch samples nothing; any texture will do
            if (texture != boundTexture)
            {
                DescriptorSet set = texture.DescriptorSet;
                vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipeline.PipelineLayout, 0, 1, &set, 0, null);
                boundTexture = texture;
            }

            vk.CmdDrawIndexed(cmd, (uint)(batch.QuadCount * 6), 1, (uint)(batch.FirstQuad * 6), 0, 0);
        }
    }

    /// <summary>The scene's depth, between being read by the picture effects and being tested against here.</summary>
    private void MoveDepth(CommandBuffer cmd, ImageLayout from, ImageLayout to)
    {
        const PipelineStageFlags readers = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ComputeShaderBit;
        const PipelineStageFlags tests = PipelineStageFlags.EarlyFragmentTestsBit | PipelineStageFlags.LateFragmentTestsBit;
        const AccessFlags tested = AccessFlags.DepthStencilAttachmentReadBit | AccessFlags.DepthStencilAttachmentWriteBit;
        bool testing = to == ImageLayout.DepthStencilAttachmentOptimal;
        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = from,
            NewLayout = to,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _deferred.DepthTarget.Image,
            SubresourceRange = new ImageSubresourceRange(FoxPipelineFactory.GetDepthAspectFlags(_deferred.DepthTarget.Format), 0, 1, 0, 1),
            SrcAccessMask = testing ? AccessFlags.None : tested,
            DstAccessMask = testing ? tested : AccessFlags.ShaderReadBit
        };
        _vulkan.Vk.CmdPipelineBarrier(cmd, testing ? readers : tests, testing ? tests : readers, 0, 0, null, 0, null, 1, &barrier);
    }

    private void TransitionSwapchainImage(CommandBuffer cmd, Image image, ImageLayout from, ImageLayout to)
    {
        bool toAttachment = to == ImageLayout.ColorAttachmentOptimal;

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = from,
            NewLayout = to,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
            // Write-after-write against the lighting pass, then hand off to present
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
            DstAccessMask = toAttachment ? AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit : AccessFlags.None
        };

        _vulkan.Vk.CmdPipelineBarrier(cmd,
            PipelineStageFlags.ColorAttachmentOutputBit,
            toAttachment ? PipelineStageFlags.ColorAttachmentOutputBit : PipelineStageFlags.BottomOfPipeBit,
            0, 0, null, 0, null, 1, &barrier);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        TextureManager.Dispose();

        foreach (var buffer in _vertexBuffers)
            buffer.Dispose();
        _indexBuffer.Dispose();

        _vulkan.Vk.DestroySampler(_vulkan.Device, _sampler, null);

        if (_ownedLayout.Handle != 0)
            _vulkan.Vk.DestroyDescriptorSetLayout(_vulkan.Device, _ownedLayout, null);
    }
}
