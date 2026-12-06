using System.Drawing;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using FontStashSharp.Interfaces;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.UI;

/// <summary>
/// FontStashSharp texture backend: atlas pages become <see cref="UiTexture"/>s owned by this manager.
/// FontStashSharp only calls into this when a new glyph is rasterized, so cached glyphs cost nothing per frame.
/// </summary>
public sealed class VulkanUiTextureManager : ITexture2DManager, IDisposable
{
    private readonly VulkanContext _vulkan;
    private readonly VulkanBufferManager _buffers;
    private readonly DescriptorSetLayout _layout;
    private readonly Sampler _sampler;
    private readonly uint _framesInFlight;
    private readonly List<UiTexture> _textures = new();

    public IReadOnlyList<UiTexture> Textures => _textures;

    public VulkanUiTextureManager(VulkanContext vulkan, VulkanBufferManager buffers, DescriptorSetLayout layout, Sampler sampler, uint framesInFlight)
    {
        _vulkan = vulkan;
        _buffers = buffers;
        _layout = layout;
        _sampler = sampler;
        _framesInFlight = framesInFlight;
    }

    public UiTexture Create(int width, int height, ReadOnlySpan<byte> initialRgba = default)
    {
        var texture = new UiTexture(_vulkan, _buffers, _layout, _sampler, width, height, _framesInFlight, initialRgba);
        _textures.Add(texture);
        return texture;
    }

    // --- ITexture2DManager ---
    public object CreateTexture(int width, int height) => Create(width, height);

    public Point GetTextureSize(object texture)
    {
        var t = (UiTexture)texture;
        return new Point(t.Width, t.Height);
    }

    public void SetTextureData(object texture, Rectangle bounds, byte[] data)
    {
        ((UiTexture)texture).SetData(bounds.X, bounds.Y, bounds.Width, bounds.Height, data);
    }

    /// <summary>Copies every dirty texture to the GPU. Call before the UI rendering scope begins.</summary>
    public void RecordUploads(CommandBuffer cmd, uint frameIndex)
    {
        foreach (var texture in _textures)
            texture.RecordUpload(cmd, frameIndex);
    }

    public void Dispose()
    {
        foreach (var texture in _textures)
            texture.Dispose();
        _textures.Clear();
    }
}
