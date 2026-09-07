using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Asswipe.Engine.Managers;
using Silk.NET.Vulkan;
using StbTrueTypeSharp;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Graphics;

public unsafe class VulkanSplashFontRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    public struct TextVertex
    {
        public Vector2 Position;
        public Vector2 TexCoord;
    }

    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;

    private readonly StbTrueType.stbtt_bakedchar[] _cdata = new StbTrueType.stbtt_bakedchar[96]; // ASCII 32..126
    private Buffer _vertexBuffer;
    private DeviceMemory _vertexMemory;
    private ulong _bufferSize;
    private void* _mappedPtr;

    public Image FontImage { get; private set; }
    public ImageView FontImageView { get; private set; }
    public DeviceMemory FontImageMemory { get; private set; }
    public Sampler FontSampler { get; private set; }

    public VulkanSplashFontRenderer(Vk vk, Device device, PhysicalDevice physicalDevice, VulkanBufferManager bufferManager, string ttfPath, float pixelHeight = 32f)
    {
        _vk = vk;
        _device = device;
        _physicalDevice = physicalDevice;

        BakeFontAtlas(ttfPath, pixelHeight, out byte[] atlasPixels, out int atlasWidth, out int atlasHeight);
        UploadFontTexture(bufferManager, atlasPixels, (uint)atlasWidth, (uint)atlasHeight);
        CreateDynamicVertexBuffer((ulong)(1024 * sizeof(TextVertex))); // Allocate max ~170 chars per splash line
    }

    private void BakeFontAtlas(string ttfPath, float pixelHeight, out byte[] pixels, out int width, out int height)
    {
        width = 512;
        height = 512;
        pixels = new byte[width * height];
        byte[] ttfBuffer = File.ReadAllBytes(ttfPath);

        fixed (byte* ttfPtr = ttfBuffer)
        fixed (byte* pixelsPtr = pixels)
        fixed (StbTrueType.stbtt_bakedchar* cdataPtr = _cdata)
        {
            StbTrueType.stbtt_BakeFontBitmap(ttfPtr, 0, pixelHeight, pixelsPtr, width, height, 32, 96, cdataPtr);
        }
    }

    private void UploadFontTexture(VulkanBufferManager bufferManager, byte[] pixels, uint width, uint height)
    {
        // Allocate Host Staging Buffer
        ulong imageSize = width * height;
        var vulkanBuffer = bufferManager.CreateBuffer(imageSize, BufferUsageFlags.TransferSrcBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);

        void* data;
        _vk.MapMemory(_device, vulkanBuffer.Memory, 0, imageSize, 0, &data);
        Marshal.Copy(pixels, 0, (IntPtr)data, (int)imageSize);
        _vk.UnmapMemory(_device, vulkanBuffer.Memory);

        // Create Optimal GPU R8_UNORM Image
        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.R8Unorm,
            Extent = new Extent3D(width, height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive
        };

        _vk.CreateImage(_device, &imageInfo, null, out var fontImage);
        FontImage = fontImage;

        _vk.GetImageMemoryRequirements(_device, FontImage, out var memReqs);
        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = bufferManager.FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        _vk.AllocateMemory(_device, &allocInfo, null, out var fontImageMem);
        FontImageMemory = fontImageMem;
        _vk.BindImageMemory(_device, FontImage, FontImageMemory, 0);

        // Copy Buffer to Image via Instant Command Execution
        bufferManager.CopyBufferToImage(stagingBuffer, FontImage, width, height);

        _vk.DestroyBuffer(_device, stagingBuffer, null);
        _vk.FreeMemory(_device, stagingMemory, null);

        // Create Image View
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = FontImage,
            ViewType = ImageViewType.Type2D,
            Format = Format.R8Unorm,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        _vk.CreateImageView(_device, &viewInfo, null, out var fontImageView);
        FontImageView = fontImageView;

        // Create Texture Sampler
        SamplerCreateInfo samplerInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MipmapMode = SamplerMipmapMode.Linear
        };
        _vk.CreateSampler(_device, &samplerInfo, null, out var fontSampler);
        FontSampler = fontSampler;
    }

    private void CreateDynamicVertexBuffer(ulong size)
    {
        _bufferSize = size;
        BufferCreateInfo bufferInfo = new()
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = BufferUsageFlags.VertexBufferBit,
            SharingMode = SharingMode.Exclusive
        };

        _vk.CreateBuffer(_device, &bufferInfo, null, out _vertexBuffer);
        _vk.GetBufferMemoryRequirements(_device, _vertexBuffer, out var memReqs);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit)
        };

        _vk.AllocateMemory(_device, &allocInfo, null, out _vertexMemory);
        _vk.BindBufferMemory(_device, _vertexBuffer, _vertexMemory, 0);
        _vk.MapMemory(_device, _vertexMemory, 0, size, 0, &_mappedPtr);
    }

    public uint BuildTextMesh(string text, float screenWidth, float screenHeight, float x, float y)
    {
        Span<TextVertex> vertices = new TextVertex[text.Length * 6];
        int vertCount = 0;

        float cursorX = x;
        float cursorY = y;

        foreach (char c in text)
        {
            if (c < 32 || c >= 128) continue;

            StbTrueType.stbtt_aligned_quad q;
            fixed (StbTrueType.stbtt_bakedchar* cdataPtr = _cdata)
            {
                StbTrueType.stbtt_GetBakedQuad(cdataPtr, 512, 512, c - 32, &cursorX, &cursorY, &q, 1);
            }

            // Convert Screen space to Normalized Device Coordinates (-1.0 to 1.0)
            float x0 = (q.x0 / screenWidth) * 2.0f - 1.0f;
            float y0 = (q.y0 / screenHeight) * 2.0f - 1.0f;
            float x1 = (q.x1 / screenWidth) * 2.0f - 1.0f;
            float y1 = (q.y1 / screenHeight) * 2.0f - 1.0f;

            // First Triangle
            vertices[vertCount++] = new TextVertex { Position = new Vector2(x0, y0), TexCoord = new Vector2(q.s0, q.t0) };
            vertices[vertCount++] = new TextVertex { Position = new Vector2(x1, y0), TexCoord = new Vector2(q.s1, q.t0) };
            vertices[vertCount++] = new TextVertex { Position = new Vector2(x0, y1), TexCoord = new Vector2(q.s0, q.t1) };

            // Second Triangle
            vertices[vertCount++] = new TextVertex { Position = new Vector2(x1, y0), TexCoord = new Vector2(q.s1, q.t0) };
            vertices[vertCount++] = new TextVertex { Position = new Vector2(x1, y1), TexCoord = new Vector2(q.s1, q.t1) };
            vertices[vertCount++] = new TextVertex { Position = new Vector2(x0, y1), TexCoord = new Vector2(q.s0, q.t1) };
        }

        // Copy mapped CPU data to dynamic Vulkan vertex buffer
        fixed (TextVertex* src = vertices)
        {
            Unsafe.CopyBlock(_mappedPtr, src, (uint)(vertCount * sizeof(TextVertex)));
        }

        return (uint)vertCount;
    }

    public void BindVertexBuffer(CommandBuffer cmd)
    {
        ulong offset = 0;
        var buf = _vertexBuffer;
        _vk.CmdBindVertexBuffers(cmd, 0, 1, &buf, &offset);
    }

    private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
    {
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out var memProperties);
        for (int i = 0; i < memProperties.MemoryTypeCount; i++)
        {
            if ((typeFilter & (1 << i)) != 0 && (memProperties.MemoryTypes[i].PropertyFlags & properties) == properties)
                return (uint)i;
        }
        throw new Exception("Failed to find suitable Vulkan memory type for font renderer!");
    }

    public void Dispose()
    {
        _vk.UnmapMemory(_device, _vertexMemory);
        _vk.DestroyBuffer(_device, _vertexBuffer, null);
        _vk.FreeMemory(_device, _vertexMemory, null);

        _vk.DestroySampler(_device, FontSampler, null);
        _vk.DestroyImageView(_device, FontImageView, null);
        _vk.DestroyImage(_device, FontImage, null);
        _vk.FreeMemory(_device, FontImageMemory, null);
    }
}