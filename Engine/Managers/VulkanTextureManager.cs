using Asswipe.Engine.Graphics;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Managers;
using Silk.NET.Vulkan;
using StbImageSharp;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Asswipe.Engine.Managers;

public class VulkanTextureManager : ResourceManager<string, VulkanTextureAsset>, IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly VulkanContext _vulkanContext;

    // ID tracking infrastructure identical to VulkanMeshManager
    private readonly Dictionary<string, uint> _pathToId = new();
    private readonly Dictionary<uint, VulkanTextureAsset> _loadedTextures = new();
    private readonly HashSet<uint> _freeTextureIds = new();
    private uint _nextTextureId = 1;

    private readonly DeferredDeletionQueue _deletionQueue = new();

    public VulkanTextureManager(VulkanContext vulkanContext)
    {
        _vulkanContext = vulkanContext;
        _vk = vulkanContext.Vk;
        _device = vulkanContext.Device;
        _physicalDevice = vulkanContext.PhysicalDevice;
    }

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

    protected override unsafe VulkanTextureAsset LoadAsset(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"Texture not found: {path}");

        using var stream = File.OpenRead(path);
        ImageResult image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);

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

        // 4. Create Image View & Sampler
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = textureImage,
            ViewType = ImageViewType.Type2D,
            Format = Format.R8G8B8A8Srgb,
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

        return new VulkanTextureAsset(_vk, _device, textureImage, textureMemory, imageView, sampler);
    }

    private unsafe void TransitionImageLayout(Image image, ImageLayout oldLayout, ImageLayout newLayout)
    {
        _vulkanContext.ExecuteSingleTimeCommands(cmdBuffer =>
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
        _vulkanContext.ExecuteSingleTimeCommands(cmdBuffer =>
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

        return new VulkanTextureAsset(_vk, _device, textureImage, textureMemory, imageView, sampler);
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

    public void Dispose()
    {
        _deletionQueue.DisposeAll();
        foreach (var texture in _loadedTextures.Values) texture.Dispose();
        _loadedTextures.Clear();
        _pathToId.Clear();
        _freeTextureIds.Clear();
    }
}