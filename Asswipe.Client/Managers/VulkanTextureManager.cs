using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Vulkan;
using Silk.NET.Vulkan;
using StbImageSharp;
using StbImageWriteSharp;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Client.Managers;

public class VulkanTextureManager : ResourceManager<string, VulkanTextureAsset>, IDisposable
{
    [Dependency] private VulkanContext _vulkan = default!;
    private Vk _vk => _vulkan.Vk;
    private Device _device => _vulkan.Device;
    private PhysicalDevice _physicalDevice => _vulkan.PhysicalDevice;

    // ID tracking infrastructure identical to VulkanMeshManager
    private readonly Dictionary<string, uint> _pathToId = new();
    private readonly Dictionary<uint, VulkanTextureAsset> _loadedTextures = new();
    private readonly HashSet<uint> _freeTextureIds = new();
    private uint _nextTextureId = 1;

    private readonly DeferredDeletionQueue _deletionQueue = new();

    public VulkanTextureManager() { }

    public void Tick()
    {
        _deletionQueue.ProcessQueue();
    }

    private void TrimFreeIds()
    {
        while (_nextTextureId > 1 && _freeTextureIds.Contains(_nextTextureId - 1))
        {
            _nextTextureId--;
            _freeTextureIds.Remove(_nextTextureId);
        }
    }

    private uint GetNextTextureId()
    {
        TrimFreeIds();

        if (_freeTextureIds.Count > 0)
        {
            uint reusedId = _freeTextureIds.First();
            _freeTextureIds.Remove(reusedId);
            return reusedId;
        }

        return _nextTextureId++;
    }

    /// <summary>Gets or loads a texture from a file path using reference counting.</summary>
    public uint GetOrLoadTexture(string path)
    {
        if (_pathToId.TryGetValue(path, out uint id))
        {
            _loadedTextures[id].AddRef();
            return id;
        }

        VulkanTextureAsset textureAsset = LoadAsset(path);
        uint newId = GetNextTextureId();

        _loadedTextures[newId] = textureAsset;
        _pathToId[path] = newId;

        return newId;
    }

    public VulkanTextureAsset? GetTexture(uint textureId)
    {
        return _loadedTextures.TryGetValue(textureId, out var texture) ? texture : null;
    }

    /// <summary>
    /// Registers an already-created programmatic texture and returns its assigned ID.
    /// </summary>
    public uint RegisterTexture(VulkanTextureAsset textureAsset)
    {
        uint newId = GetNextTextureId();
        string generatedKey = $"__registered_texture_{newId}";

        _loadedTextures[newId] = textureAsset;
        _pathToId[generatedKey] = newId;

        return newId;
    }

    /// <summary>
    /// Registers an already-created programmatic texture with a custom name key and returns its assigned ID.
    /// </summary>
    public uint RegisterTexture(string nameKey, VulkanTextureAsset textureAsset)
    {
        uint newId = GetNextTextureId();
        _loadedTextures[newId] = textureAsset;

        if (!string.IsNullOrEmpty(nameKey))
        {
            _pathToId[nameKey] = newId;
        }

        return newId;
    }

    public void UnloadTexture(uint textureId)
    {
        if (!_loadedTextures.TryGetValue(textureId, out var textureAsset)) return;

        if (textureAsset.ReleaseRef() > 0)
            return;

        // Defer deletion safely using the frame-lagged deletion queue
        _deletionQueue.Enqueue(textureAsset);
        _loadedTextures.Remove(textureId);

        string? targetKey = null;
        foreach (var pair in _pathToId)
        {
            if (pair.Value == textureId) { targetKey = pair.Key; break; }
        }
        if (targetKey != null) _pathToId.Remove(targetKey);

        _freeTextureIds.Add(textureId);
        TrimFreeIds();
    }

    private readonly Dictionary<string, Vector3> _averages = new();

    /// <summary>What colour a loaded file looks from far away (linear), white for others.</summary>
    public Vector3 AverageOf(string path) => _averages.TryGetValue(path, out var color) ? color : Vector3.One;

    /// <summary>The average of sRGB pixels with an alpha that says how much each counts.</summary>
    private static Vector3 AverageOf(byte[] rgba)
    {
        var (sum, weight) = (Vector3.Zero, 0f);
        int step = Math.Max(1, rgba.Length / 4 / 4096) * 4; // a few thousand are enough
        for (int i = 0; i + 3 < rgba.Length; i += step)
        {
            var color = new Vector3(rgba[i], rgba[i + 1], rgba[i + 2]) / 255f;
            float alpha = rgba[i + 3] / 255f;
            sum += new Vector3(MathF.Pow(color.X, 2.2f), MathF.Pow(color.Y, 2.2f), MathF.Pow(color.Z, 2.2f)) * alpha;
            weight += alpha;
        }
        return weight > 0f ? sum / weight : Vector3.One;
    }

    protected override unsafe VulkanTextureAsset LoadAsset(string path)
    {
        string resolved = Asswipe.Shared.Engine.AssetPaths.Resolve(path);
        if (!File.Exists(resolved)) throw new FileNotFoundException($"Texture not found: {path}");

        using var stream = File.OpenRead(resolved);
        ImageResult image = ImageResult.FromStream(stream, StbImageSharp.ColorComponents.RedGreenBlueAlpha);

        _averages[path] = AverageOf(image.Data);

        ulong imageSize = (ulong)(image.Width * image.Height * 4);

        // 1. Create Staging Buffer
        CreateBuffer(imageSize, BufferUsageFlags.TransferSrcBit,
                     MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                     out Buffer stagingBuffer, out DeviceMemory stagingMemory);

        void* data;
        _vk.MapMemory(_device, stagingMemory, 0, imageSize, 0, &data);
        fixed (byte* ptr = image.Data) System.Buffer.MemoryCopy(ptr, data, imageSize, imageSize);
        _vk.UnmapMemory(_device, stagingMemory);

        // 2. Create GPU Image
        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D((uint)image.Width, (uint)image.Height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Format = Format.R8G8B8A8Srgb,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive,
            Samples = SampleCountFlags.Count1Bit
        };

        _vk.CreateImage(_device, &imageInfo, null, out Image textureImage);
        _vk.GetImageMemoryRequirements(_device, textureImage, out var memReqs);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        _vk.AllocateMemory(_device, &allocInfo, null, out DeviceMemory textureMemory);
        _vk.BindImageMemory(_device, textureImage, textureMemory, 0);

        // 3. Transition & Copy Staging Buffer to Image
        TransitionImageLayout(textureImage, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
        CopyBufferToImage(stagingBuffer, textureImage, (uint)image.Width, (uint)image.Height);
        TransitionImageLayout(textureImage, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);

        _vk.DestroyBuffer(_device, stagingBuffer, null);
        _vk.FreeMemory(_device, stagingMemory, null);

        var format = Format.R8G8B8A8Srgb;
        // 4. Create Image View & Sampler
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = textureImage,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };
        _vk.CreateImageView(_device, &viewInfo, null, out ImageView imageView);

        SamplerCreateInfo samplerInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = SamplerAddressMode.Repeat,
            AddressModeV = SamplerAddressMode.Repeat,
            AddressModeW = SamplerAddressMode.Repeat,
            MipLodBias = 0.0f,
            AnisotropyEnable = true,
            MaxAnisotropy = 16,
            MinLod = 0.0f,
            MaxLod = 1.0f,
            BorderColor = BorderColor.FloatOpaqueBlack,
            UnnormalizedCoordinates = false
        };
        _vk.CreateSampler(_device, &samplerInfo, null, out Sampler sampler);

        return new VulkanTextureAsset(_vk, _device, textureImage, textureMemory, imageView, sampler, format);
    }

    private unsafe void TransitionImageLayout(Image image, ImageLayout oldLayout, ImageLayout newLayout)
    {
        _vulkan.ExecuteSingleTimeCommands(cmdBuffer =>
        {
            ImageMemoryBarrier barrier = new()
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = oldLayout,
                NewLayout = newLayout,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
            };

            PipelineStageFlags sourceStage;
            PipelineStageFlags destinationStage;

            if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.TransferDstOptimal)
            {
                barrier.SrcAccessMask = 0;
                barrier.DstAccessMask = AccessFlags.TransferWriteBit;
                sourceStage = PipelineStageFlags.TopOfPipeBit;
                destinationStage = PipelineStageFlags.TransferBit;
            }
            else if (oldLayout == ImageLayout.TransferDstOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
                barrier.DstAccessMask = AccessFlags.ShaderReadBit;
                sourceStage = PipelineStageFlags.TransferBit;
                destinationStage = PipelineStageFlags.FragmentShaderBit;
            }
            else if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.General)
            {
                barrier.SrcAccessMask = 0;
                barrier.DstAccessMask = AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit;
                sourceStage = PipelineStageFlags.TopOfPipeBit;
                destinationStage = PipelineStageFlags.ComputeShaderBit;
            }
            else
            {
                barrier.SrcAccessMask = AccessFlags.MemoryWriteBit;
                barrier.DstAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;
                sourceStage = PipelineStageFlags.AllCommandsBit;
                destinationStage = PipelineStageFlags.AllCommandsBit;
            }

            _vk.CmdPipelineBarrier(cmdBuffer, sourceStage, destinationStage, 0, 0, null, 0, null, 1, &barrier);
        });
    }

    private unsafe void CopyBufferToImage(Buffer buffer, Image image, uint width, uint height)
    {
        _vulkan.ExecuteSingleTimeCommands(cmdBuffer =>
        {
            BufferImageCopy region = new()
            {
                BufferOffset = 0,
                BufferRowLength = 0,
                BufferImageHeight = 0,
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                ImageOffset = new Offset3D(0, 0, 0),
                ImageExtent = new Extent3D(width, height, 1)
            };

            _vk.CmdCopyBufferToImage(cmdBuffer, buffer, image, ImageLayout.TransferDstOptimal, 1, &region);
        });
    }

    /// <summary>
    /// Creates a flexible storage or data-palette texture on the GPU.
    /// </summary>
    public unsafe VulkanTextureAsset CreateStorageTexture(
        uint width,
        uint height,
        Format format = Format.R16G16B16A16Sfloat,
        Filter magFilter = Filter.Linear,
        Filter minFilter = Filter.Linear,
        SamplerMipmapMode mipmapMode = SamplerMipmapMode.Linear,
        SamplerAddressMode addressMode = SamplerAddressMode.ClampToEdge)
    {
        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(width, height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Format = format,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive,
            Samples = SampleCountFlags.Count1Bit
        };

        _vk.CreateImage(_device, &imageInfo, null, out Image textureImage);
        _vk.GetImageMemoryRequirements(_device, textureImage, out MemoryRequirements memReqs);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        _vk.AllocateMemory(_device, &allocInfo, null, out DeviceMemory textureMemory);
        _vk.BindImageMemory(_device, textureImage, textureMemory, 0);

        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = textureImage,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        _vk.CreateImageView(_device, &viewInfo, null, out ImageView imageView);

        SamplerCreateInfo samplerInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = magFilter,
            MinFilter = minFilter,
            MipmapMode = mipmapMode,
            AddressModeU = addressMode,
            AddressModeV = addressMode,
            AddressModeW = addressMode,
            MipLodBias = 0.0f,
            AnisotropyEnable = false,
            MaxAnisotropy = 1.0f,
            MinLod = 0.0f,
            MaxLod = 1.0f,
            BorderColor = BorderColor.FloatOpaqueBlack,
            UnnormalizedCoordinates = false
        };

        _vk.CreateSampler(_device, &samplerInfo, null, out Sampler sampler);

        return new VulkanTextureAsset(_vk, _device, textureImage, textureMemory, imageView, sampler, format);
    }

    /// <summary>
    /// Returns a texture array.
    /// </summary>
    public unsafe uint CreateTextureArray(IReadOnlyList<string> texturePaths, Format format = Format.R8G8B8A8Srgb)
    {
        if (texturePaths == null || texturePaths.Count == 0)
            throw new ArgumentException("At least one texture path is required.", nameof(texturePaths));

        uint layerCount = (uint)texturePaths.Count;

        // 1. Decode all images and validate identical dimensions
        var images = new ImageResult[layerCount];
        for (int i = 0; i < layerCount; i++)
        {
            if (!File.Exists(texturePaths[i]))
                throw new FileNotFoundException($"Texture not found: {texturePaths[i]}");

            using var stream = File.OpenRead(texturePaths[i]);
            images[i] = ImageResult.FromStream(stream, StbImageSharp.ColorComponents.RedGreenBlueAlpha);

            if (i > 0 && (images[i].Width != images[0].Width || images[i].Height != images[0].Height))
                throw new InvalidOperationException($"Texture array mismatch at '{texturePaths[i]}': all layers must be {images[0].Width}x{images[0].Height}.");
        }

        var layers = new byte[layerCount][];
        for (int i = 0; i < layerCount; i++) layers[i] = images[i].Data;

        return CreateTextureArray(layers, (uint)images[0].Width, (uint)images[0].Height, format);
    }

    /// <summary>
    /// Creates a 2D RGBA8 texture from memory with optional CPU mipmaps and independent U/V wrap modes
    /// (e.g. Repeat on U + ClampToEdge on V for X-seamless trim sheets).
    /// </summary>
    public unsafe uint CreateTexture2D(
        byte[] rgba,
        uint width,
        uint height,
        Format format = Format.R8G8B8A8Srgb,
        bool mipmaps = true,
        SamplerAddressMode addressU = SamplerAddressMode.Repeat,
        SamplerAddressMode addressV = SamplerAddressMode.ClampToEdge)
    {
        uint mipCount = mipmaps ? (uint)BitOperations.Log2(Math.Max(width, height)) + 1 : 1;
        ulong totalBytes = 0;
        for (int m = 0; m < mipCount; m++)
            totalBytes += (ulong)Math.Max(1u, width >> m) * Math.Max(1u, height >> m) * 4;

        CreateBuffer(totalBytes, BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out Buffer stagingBuffer, out DeviceMemory stagingMemory);

        void* mappedPtr;
        _vk.MapMemory(_device, stagingMemory, 0, totalBytes, 0, &mappedPtr);
        byte* dstBase = (byte*)mappedPtr;
        var regions = new BufferImageCopy[mipCount];
        ulong off = 0;
        byte[] level = rgba;
        uint lw = width, lh = height;
        for (uint m = 0; m < mipCount; m++)
        {
            ulong levelBytes = (ulong)lw * lh * 4;
            fixed (byte* srcPtr = level)
                System.Buffer.MemoryCopy(srcPtr, dstBase + off, levelBytes, levelBytes);
            regions[m] = new BufferImageCopy
            {
                BufferOffset = off,
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, m, 0, 1),
                ImageExtent = new Extent3D(lw, lh, 1)
            };
            off += levelBytes;
            if (m + 1 < mipCount) level = HalveRgba(level, ref lw, ref lh);
        }
        _vk.UnmapMemory(_device, stagingMemory);

        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(width, height, 1),
            MipLevels = mipCount,
            ArrayLayers = 1,
            Format = format,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive,
            Samples = SampleCountFlags.Count1Bit
        };
        _vk.CreateImage(_device, &imageInfo, null, out Image image);
        _vk.GetImageMemoryRequirements(_device, image, out MemoryRequirements memReqs);
        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        _vk.AllocateMemory(_device, &allocInfo, null, out DeviceMemory memory);
        _vk.BindImageMemory(_device, image, memory, 0);

        TransitionArrayImageLayout(image, 1, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
        CopyStagingToArrayLayers(stagingBuffer, image, regions);
        TransitionArrayImageLayout(image, 1, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);
        _vk.DestroyBuffer(_device, stagingBuffer, null);
        _vk.FreeMemory(_device, stagingMemory, null);

        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = image,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mipCount, 0, 1)
        };
        _vk.CreateImageView(_device, &viewInfo, null, out ImageView view);

        SamplerCreateInfo samplerInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = addressU,
            AddressModeV = addressV,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            AnisotropyEnable = true,
            MaxAnisotropy = 16,
            MinLod = 0f,
            MaxLod = mipmaps ? mipCount - 1 : 0f,
            BorderColor = BorderColor.FloatOpaqueBlack
        };
        _vk.CreateSampler(_device, &samplerInfo, null, out Sampler sampler);

        var asset = new VulkanTextureAsset(_vk, _device, image, memory, view, sampler, format);
        return RegisterTexture(asset);
    }

    /// <summary>
    /// Builds a 2D texture array from raw RGBA8 layers (all <paramref name="width"/> x <paramref name="height"/>) and
    /// registers it. One descriptor then serves every layer, so instances that use different layers (picked per
    /// instance or per triangle in the shader) still draw in a single instanced call.
    /// </summary>
    public unsafe uint CreateTextureArray(IReadOnlyList<byte[]> rgbaLayers, uint width, uint height, Format format = Format.R8G8B8A8Srgb, bool mipmaps = false)
    {
        if (rgbaLayers == null || rgbaLayers.Count == 0)
            throw new ArgumentException("At least one layer is required.", nameof(rgbaLayers));

        uint layerCount = (uint)rgbaLayers.Count;
        ulong singleLayerBytes = (ulong)(width * height * 4);
        for (int i = 0; i < layerCount; i++)
        {
            if ((ulong)rgbaLayers[i].Length < singleLayerBytes)
                throw new ArgumentException($"Layer {i} holds {rgbaLayers[i].Length} bytes; {width}x{height} RGBA needs {singleLayerBytes}.", nameof(rgbaLayers));
        }

        // Mip levels are box-filtered on the CPU and uploaded with level 0 (for tiled textures seen at a distance).
        uint mipCount = mipmaps ? (uint)BitOperations.Log2(Math.Max(width, height)) + 1 : 1;
        ulong layerChainBytes = 0;
        for (int m = 0; m < mipCount; m++)
            layerChainBytes += (ulong)Math.Max(1u, width >> m) * Math.Max(1u, height >> m) * 4;
        ulong totalBytes = layerChainBytes * layerCount;

        // 2. Pack every level of all layers contiguously into one staging buffer
        CreateBuffer(
            totalBytes,
            BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out Buffer stagingBuffer,
            out DeviceMemory stagingMemory
        );

        void* mappedPtr;
        _vk.MapMemory(_device, stagingMemory, 0, totalBytes, 0, &mappedPtr);
        byte* dstBase = (byte*)mappedPtr;

        var regions = new BufferImageCopy[layerCount * mipCount];
        ulong stagingOffset = 0;
        for (int i = 0; i < layerCount; i++)
        {
            byte[] level = rgbaLayers[i];
            uint w = width, h = height;
            for (uint m = 0; m < mipCount; m++)
            {
                ulong levelBytes = (ulong)w * h * 4;
                fixed (byte* srcPtr = level)
                {
                    System.Buffer.MemoryCopy(srcPtr, dstBase + stagingOffset, levelBytes, levelBytes);
                }
                regions[i * mipCount + m] = new BufferImageCopy
                {
                    BufferOffset = stagingOffset,
                    ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, m, (uint)i, 1),
                    ImageExtent = new Extent3D(w, h, 1)
                };
                stagingOffset += levelBytes;
                if (m + 1 < mipCount) level = HalveRgba(level, ref w, ref h);
            }
        }

        _vk.UnmapMemory(_device, stagingMemory);

        // 3. Create 2D Array VkImage (ArrayLayers = layerCount)
        ImageCreateInfo imageInfo = new()
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Extent = new Extent3D(width, height, 1),
            MipLevels = mipCount,
            ArrayLayers = layerCount,
            Format = format,
            Tiling = ImageTiling.Optimal,
            InitialLayout = ImageLayout.Undefined,
            Usage = ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive,
            Samples = SampleCountFlags.Count1Bit
        };

        _vk.CreateImage(_device, &imageInfo, null, out Image arrayImage);
        _vk.GetImageMemoryRequirements(_device, arrayImage, out MemoryRequirements memReqs);

        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        _vk.AllocateMemory(_device, &allocInfo, null, out DeviceMemory arrayMemory);
        _vk.BindImageMemory(_device, arrayImage, arrayMemory, 0);

        // 4. Transition all layers, copy each layer from staging offset, and transition to ShaderReadOnlyOptimal
        TransitionArrayImageLayout(arrayImage, layerCount, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);
        CopyStagingToArrayLayers(stagingBuffer, arrayImage, regions);
        TransitionArrayImageLayout(arrayImage, layerCount, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);

        _vk.DestroyBuffer(_device, stagingBuffer, null);
        _vk.FreeMemory(_device, stagingMemory, null);

        // 5. Create ImageView with ViewType = Type2DArray and BaseArrayLayer=0, LayerCount=layerCount
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = arrayImage,
            ViewType = ImageViewType.Type2DArray,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mipCount, 0, layerCount)
        };
        _vk.CreateImageView(_device, &viewInfo, null, out ImageView imageView);

        // 6. Create Sampler
        SamplerCreateInfo samplerInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = SamplerAddressMode.Repeat,
            AddressModeV = SamplerAddressMode.Repeat,
            AddressModeW = SamplerAddressMode.Repeat,
            MipLodBias = 0.0f,
            AnisotropyEnable = true,
            MaxAnisotropy = 16,
            MinLod = 0.0f,
            MaxLod = mipmaps ? mipCount - 1 : 1.0f,
            BorderColor = BorderColor.FloatOpaqueBlack,
            UnnormalizedCoordinates = false
        };
        _vk.CreateSampler(_device, &samplerInfo, null, out Sampler sampler);

        var asset = new VulkanTextureAsset(_vk, _device, arrayImage, arrayMemory, imageView, sampler, format);
        return RegisterTexture(asset);
    }

    private static byte[] HalveRgba(byte[] source, ref uint width, ref uint height)
    {
        uint w = Math.Max(1u, width / 2), h = Math.Max(1u, height / 2);
        var result = new byte[w * h * 4];
        for (uint y = 0; y < h; y++)
            for (uint x = 0; x < w; x++)
            {
                uint x0 = x * 2, x1 = Math.Min(x0 + 1, width - 1);
                uint y0 = y * 2, y1 = Math.Min(y0 + 1, height - 1);
                for (uint c = 0; c < 4; c++)
                {
                    int sum = source[(y0 * width + x0) * 4 + c] + source[(y0 * width + x1) * 4 + c]
                            + source[(y1 * width + x0) * 4 + c] + source[(y1 * width + x1) * 4 + c];
                    result[(y * w + x) * 4 + c] = (byte)((sum + 2) / 4);
                }
            }
        width = w;
        height = h;
        return result;
    }

    private unsafe void TransitionArrayImageLayout(Image image, uint layerCount, ImageLayout oldLayout, ImageLayout newLayout)
    {
        _vulkan.ExecuteSingleTimeCommands(cmdBuffer =>
        {
            ImageMemoryBarrier barrier = new()
            {
                SType = StructureType.ImageMemoryBarrier,
                OldLayout = oldLayout,
                NewLayout = newLayout,
                SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
                DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
                Image = image,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, Vk.RemainingMipLevels, 0, layerCount)
            };

            PipelineStageFlags sourceStage;
            PipelineStageFlags destinationStage;

            if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.TransferDstOptimal)
            {
                barrier.SrcAccessMask = 0;
                barrier.DstAccessMask = AccessFlags.TransferWriteBit;
                sourceStage = PipelineStageFlags.TopOfPipeBit;
                destinationStage = PipelineStageFlags.TransferBit;
            }
            else if (oldLayout == ImageLayout.TransferDstOptimal && newLayout == ImageLayout.ShaderReadOnlyOptimal)
            {
                barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
                barrier.DstAccessMask = AccessFlags.ShaderReadBit;
                sourceStage = PipelineStageFlags.TransferBit;
                destinationStage = PipelineStageFlags.FragmentShaderBit;
            }
            else
            {
                barrier.SrcAccessMask = AccessFlags.MemoryWriteBit;
                barrier.DstAccessMask = AccessFlags.MemoryReadBit | AccessFlags.MemoryWriteBit;
                sourceStage = PipelineStageFlags.AllCommandsBit;
                destinationStage = PipelineStageFlags.AllCommandsBit;
            }

            _vk.CmdPipelineBarrier(cmdBuffer, sourceStage, destinationStage, 0, 0, null, 0, null, 1, &barrier);
        });
    }

    private unsafe void CopyStagingToArrayLayers(Buffer stagingBuffer, Image arrayImage, BufferImageCopy[] regions)
    {
        _vulkan.ExecuteSingleTimeCommands(cmdBuffer =>
        {
            fixed (BufferImageCopy* regionPtr = regions)
            {
                _vk.CmdCopyBufferToImage(cmdBuffer, stagingBuffer, arrayImage, ImageLayout.TransferDstOptimal, (uint)regions.Length, regionPtr);
            }
        });
    }

    /// <summary>
    /// Uploads an array/span of bone matrices to the bone texture.
    /// Each Matrix4x4 takes 4 consecutive R32G32B32A32 texels.
    /// </summary>
    public unsafe void UpdateBoneMatrixTexture(
        VulkanTextureAsset boneTexture,
        ReadOnlySpan<System.Numerics.Matrix4x4> matrices,
        uint width = 1024,
        uint height = 1024)
    {
        if (matrices.IsEmpty) return;

        // Each matrix requires 4 Vector4 texels = 64 bytes
        ulong dataSize = (ulong)(matrices.Length * sizeof(System.Numerics.Matrix4x4));

        // 1. Create a temporary Staging Buffer for the matrix data
        CreateBuffer(
            dataSize,
            BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out Buffer stagingBuffer,
            out DeviceMemory stagingMemory
        );

        // 2. Map and copy matrices into staging memory in row-major layout
        void* mappedPtr;
        _vk.MapMemory(_device, stagingMemory, 0, dataSize, 0, &mappedPtr);

        fixed (System.Numerics.Matrix4x4* srcPtr = matrices)
        {
            System.Buffer.MemoryCopy(srcPtr, mappedPtr, dataSize, dataSize);
        }

        _vk.UnmapMemory(_device, stagingMemory);

        // 3. Perform image layout transitions and GPU buffer-to-image copy
        TransitionImageLayout(boneTexture.Image, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferDstOptimal);
        CopyBufferToImage(stagingBuffer, boneTexture.Image, width, height);
        TransitionImageLayout(boneTexture.Image, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal);

        // 4. Free the CPU staging resources
        _vk.DestroyBuffer(_device, stagingBuffer, null);
        _vk.FreeMemory(_device, stagingMemory, null);
    }

    private unsafe void CreateBuffer(ulong size, BufferUsageFlags usage, MemoryPropertyFlags properties, out Buffer buffer, out DeviceMemory memory)
    {
        BufferCreateInfo bufferInfo = new() { SType = StructureType.BufferCreateInfo, Size = size, Usage = usage, SharingMode = SharingMode.Exclusive };
        _vk.CreateBuffer(_device, &bufferInfo, null, out buffer);
        _vk.GetBufferMemoryRequirements(_device, buffer, out var memReqs);

        MemoryAllocateInfo allocInfo = new() { SType = StructureType.MemoryAllocateInfo, AllocationSize = memReqs.Size, MemoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, properties) };
        _vk.AllocateMemory(_device, &allocInfo, null, out memory);
        _vk.BindBufferMemory(_device, buffer, memory, 0);
    }

    private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
    {
        _vk.GetPhysicalDeviceMemoryProperties(_physicalDevice, out PhysicalDeviceMemoryProperties memProperties);
        for (int i = 0; i < memProperties.MemoryTypeCount; i++)
            if ((typeFilter & 1 << i) != 0 && (memProperties.MemoryTypes[i].PropertyFlags & properties) == properties) return (uint)i;
        throw new Exception("Suitable Vulkan memory type not found.");
    }

    public unsafe void SaveTextureToDisk(
    uint textureId,
    string filePath,
    uint width,
    uint height,
    Format format = Format.R16G16B16A16Sfloat)
    {
        VulkanTextureAsset? texture = GetTexture(textureId);
        if (texture == null)
            throw new ArgumentException($"Texture ID {textureId} not found.", nameof(textureId));

        // Determine bytes per pixel based on VkFormat
        uint bytesPerPixel = format switch
        {
            Format.R8G8B8A8Srgb or Format.R8G8B8A8Unorm => 4,
            Format.R16G16B16A16Sfloat or Format.R16G16B16A16Unorm => 8,
            Format.R32G32B32A32Sfloat => 16,
            _ => throw new NotSupportedException($"Format {format} is not supported for disk export.")
        };

        ulong imageSizeBytes = (ulong)(width * height * bytesPerPixel);

        // 1. Create Staging Buffer with correct size
        CreateBuffer(
            imageSizeBytes,
            BufferUsageFlags.TransferDstBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out Buffer stagingBuffer,
            out DeviceMemory stagingMemory
        );

        // 2. Layout Transition & GPU Copy
        TransitionImageLayout(texture.Image, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal);
        CopyImageToBuffer(texture.Image, stagingBuffer, width, height);
        TransitionImageLayout(texture.Image, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal);

        // 3. Map Staging Buffer
        void* mappedPtr;
        _vk.MapMemory(_device, stagingMemory, 0, imageSizeBytes, 0, &mappedPtr);

        // 4. Convert format to 8-bit RGBA for STB image saver
        byte[] rgba8Data = new byte[width * height * 4];

        if (format == Format.R16G16B16A16Sfloat)
        {
            ReadOnlySpan<Half> srcHalf = new(mappedPtr, (int)(width * height * 4));
            for (int i = 0; i < srcHalf.Length; i++)
            {
                float floatVal = (float)srcHalf[i];
                rgba8Data[i] = (byte)Math.Clamp(floatVal * 255.0f, 0.0f, 255.0f);
            }
        }
        else if (format == Format.R8G8B8A8Srgb || format == Format.R8G8B8A8Unorm)
        {
            fixed (byte* dstPtr = rgba8Data)
            {
                System.Buffer.MemoryCopy(mappedPtr, dstPtr, imageSizeBytes, imageSizeBytes);
            }
        }

        _vk.UnmapMemory(_device, stagingMemory);

        // 5. Cleanup Staging Resources
        _vk.DestroyBuffer(_device, stagingBuffer, null);
        _vk.FreeMemory(_device, stagingMemory, null);

        // 6. Write image to PNG
        using var stream = File.OpenWrite(filePath);
        var writer = new ImageWriter();
        if (filePath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            writer.WritePng(rgba8Data, (int)width, (int)height, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, stream);
        else if (filePath.EndsWith(".hdr", StringComparison.OrdinalIgnoreCase))
            writer.WriteHdr(rgba8Data, (int)width, (int)height, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, stream);
        else
            throw new NotSupportedException($"File extension not supported for saving: {filePath}");
    }

    /// <summary>Captures a presented swapchain image to a PNG file on disk (handling BGRA->RGBA swizzle).</summary>
    public unsafe void SaveSwapchainImageToPng(Image image, uint width, uint height, Format format, string filePath)
    {
        if (width == 0 || height == 0) return;
        _vk.DeviceWaitIdle(_device);

        ulong imageSizeBytes = (ulong)width * height * 4;
        CreateBuffer(
            imageSizeBytes,
            BufferUsageFlags.TransferDstBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out Buffer stagingBuffer,
            out DeviceMemory stagingMemory
        );

        TransitionImageLayout(image, ImageLayout.PresentSrcKhr, ImageLayout.TransferSrcOptimal);
        CopyImageToBuffer(image, stagingBuffer, width, height);
        TransitionImageLayout(image, ImageLayout.TransferSrcOptimal, ImageLayout.PresentSrcKhr);

        void* mappedPtr;
        _vk.MapMemory(_device, stagingMemory, 0, imageSizeBytes, 0, &mappedPtr);

        byte[] rgba8 = new byte[width * height * 4];
        fixed (byte* dstPtr = rgba8)
        {
            System.Buffer.MemoryCopy(mappedPtr, dstPtr, imageSizeBytes, imageSizeBytes);
        }

        _vk.UnmapMemory(_device, stagingMemory);
        _vk.DestroyBuffer(_device, stagingBuffer, null);
        _vk.FreeMemory(_device, stagingMemory, null);

        bool isBgra = format is Format.B8G8R8A8Srgb or Format.B8G8R8A8Unorm;
        for (int i = 0; i < rgba8.Length; i += 4)
        {
            if (isBgra) (rgba8[i], rgba8[i + 2]) = (rgba8[i + 2], rgba8[i]);
            rgba8[i + 3] = 255;
        }

        string? dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var stream = File.Create(filePath);
        new ImageWriter().WritePng(rgba8, (int)width, (int)height, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, stream);
    }

    private unsafe void CopyImageToBuffer(Image image, Buffer buffer, uint width, uint height)
    {
        _vulkan.ExecuteSingleTimeCommands(cmdBuffer =>
        {
            BufferImageCopy region = new()
            {
                BufferOffset = 0,
                BufferRowLength = 0,
                BufferImageHeight = 0,
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                ImageOffset = new Offset3D(0, 0, 0),
                ImageExtent = new Extent3D(width, height, 1)
            };

            _vk.CmdCopyImageToBuffer(cmdBuffer, image, ImageLayout.TransferSrcOptimal, buffer, 1, &region);
        });
    }

    public unsafe float[] GetTextureData(uint textureId, uint width, uint height)
    {
        VulkanTextureAsset? texture = GetTexture(textureId);
        if (texture == null)
            throw new ArgumentException($"Texture ID {textureId} not found.", nameof(textureId));

        // 1. Determine Bytes per Pixel and Channel Layout from Image Format
        uint bytesPerPixel = GetFormatBytesPerPixel(texture.Format);
        uint channelsPerPixel = GetFormatChannelCount(texture.Format);
        ulong bufferSize = (ulong)(width * height * bytesPerPixel);

        // 2. Allocate Host-Visible CPU Staging Buffer
        CreateBuffer(
            bufferSize,
            BufferUsageFlags.TransferDstBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out Buffer stagingBuffer,
            out DeviceMemory stagingMemory
        );

        TransitionImageLayout(texture.Image, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal);
        CopyImageToBuffer(texture.Image, stagingBuffer, width, height);
        TransitionImageLayout(texture.Image, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal);

        // Transition from current layout to TransferSrcOptimal

        // 4. Read raw GPU memory bytes
        byte[] rawBytes = new byte[bufferSize];
        void* mappedPtr;
        _vk.MapMemory(_device, stagingMemory, 0, bufferSize, 0, &mappedPtr);

        fixed (byte* dstPtr = rawBytes)
        {
            System.Buffer.MemoryCopy(mappedPtr, dstPtr, bufferSize, bufferSize);
        }

        _vk.UnmapMemory(_device, stagingMemory);

        // Free Staging Buffer
        _vk.DestroyBuffer(_device, stagingBuffer, null);
        _vk.FreeMemory(_device, stagingMemory, null);

        // 5. Unpack/Decode Any Format into Normalized Float Array (4 floats RGBA per pixel)
        return DecodeBytesToFloatArray(rawBytes, texture.Format, width, height);
    }

    private static float[] DecodeBytesToFloatArray(byte[] rawBytes, Format format, uint width, uint height)
    {
        uint totalPixels = width * height;
        float[] floats = new float[totalPixels * 4]; // Output normalized RGBA float array

        switch (format)
        {
            // 128-bit 32-bit Floating Point Formats
            case Format.R32G32B32A32Sfloat:
                MemoryMarshal.Cast<byte, float>(rawBytes).CopyTo(floats);
                break;

            case Format.R32Sfloat:
                var r32Span = MemoryMarshal.Cast<byte, float>(rawBytes);
                for (int i = 0; i < totalPixels; i++)
                {
                    floats[i * 4] = r32Span[i]; // Red channel
                }
                break;

            // 64-bit 16-bit Floating Point Formats (Half-Precision)
            case Format.R16G16B16A16Sfloat:
                var halfSpan4 = MemoryMarshal.Cast<byte, Half>(rawBytes);
                for (int i = 0; i < totalPixels * 4; i++)
                {
                    floats[i] = (float)halfSpan4[i];
                }
                break;

            case Format.R16Sfloat:
                var halfSpan1 = MemoryMarshal.Cast<byte, Half>(rawBytes);
                for (int i = 0; i < totalPixels; i++)
                {
                    floats[i * 4] = (float)halfSpan1[i];
                }
                break;

            // 32-bit 8-bit Normalized Formats (UNORM / SRGB)
            case Format.R8G8B8A8Unorm:
            case Format.R8G8B8A8Srgb:
                for (int i = 0; i < totalPixels; i++)
                {
                    floats[i * 4 + 0] = rawBytes[i * 4 + 0] / 255.0f;
                    floats[i * 4 + 1] = rawBytes[i * 4 + 1] / 255.0f;
                    floats[i * 4 + 2] = rawBytes[i * 4 + 2] / 255.0f;
                    floats[i * 4 + 3] = rawBytes[i * 4 + 3] / 255.0f;
                }
                break;

            case Format.B8G8R8A8Unorm:
            case Format.B8G8R8A8Srgb:
                for (int i = 0; i < totalPixels; i++)
                {
                    floats[i * 4 + 0] = rawBytes[i * 4 + 2] / 255.0f; // BGR -> R
                    floats[i * 4 + 1] = rawBytes[i * 4 + 1] / 255.0f; // G
                    floats[i * 4 + 2] = rawBytes[i * 4 + 0] / 255.0f; // B
                    floats[i * 4 + 3] = rawBytes[i * 4 + 3] / 255.0f; // A
                }
                break;

            case Format.R8Unorm:
                for (int i = 0; i < totalPixels; i++)
                {
                    floats[i * 4] = rawBytes[i] / 255.0f;
                }
                break;

            default:
                throw new NotSupportedException($"Vulkan format {format} decoder is not implemented yet.");
        }

        return floats;
    }

    private static uint GetFormatBytesPerPixel(Format format) => format switch
    {
        Format.R8Unorm or Format.R8SNorm or Format.R8Uint or Format.R8Sint => 1,
        Format.R8G8Unorm or Format.R16Sfloat or Format.R16Unorm or Format.R16Uint => 2,
        Format.R8G8B8A8Unorm or Format.R8G8B8A8Srgb or Format.B8G8R8A8Unorm or Format.R32Sfloat or Format.R16G16Sfloat => 4,
        Format.R16G16B16A16Sfloat or Format.R16G16B16A16Unorm or Format.R32G32Sfloat => 8,
        Format.R32G32B32Sfloat => 12,
        Format.R32G32B32A32Sfloat or Format.R32G32B32A32Uint => 16,
        _ => throw new ArgumentOutOfRangeException(nameof(format), $"Unsupported format {format}")
    };

    private static uint GetFormatChannelCount(Format format) => format switch
    {
        Format.R8Unorm or Format.R16Sfloat or Format.R32Sfloat => 1,
        Format.R8G8Unorm or Format.R16G16Sfloat or Format.R32G32Sfloat => 2,
        Format.R32G32B32Sfloat => 3,
        Format.R8G8B8A8Unorm or Format.B8G8R8A8Unorm or Format.R16G16B16A16Sfloat or Format.R32G32B32A32Sfloat => 4,
        _ => 4
    };

    public void Dispose()
    {
        _deletionQueue.DisposeAll();
        foreach (var texture in _loadedTextures.Values) texture.Dispose();
        _loadedTextures.Clear();
        _pathToId.Clear();
        _freeTextureIds.Clear();
    }
}
