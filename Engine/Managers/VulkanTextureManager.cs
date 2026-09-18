using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Managers;
using Silk.NET.Vulkan;
using StbImageSharp;
using Buffer = Silk.NET.Vulkan.Buffer;

public class VulkanTextureManager : ResourceManager<string, VulkanTextureAsset>
{
    private readonly Vk _vk;
    private readonly Device _device;
    private readonly PhysicalDevice _physicalDevice;
    private readonly VulkanContext _vulkanContext;

    public VulkanTextureManager(VulkanContext vulkanContext)
    {
        _vulkanContext = vulkanContext;
        _vk = vulkanContext.Vk; _device = vulkanContext.Device; _physicalDevice = vulkanContext.PhysicalDevice;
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
            AddressModeU = SamplerAddressMode.Repeat,
            AddressModeV = SamplerAddressMode.Repeat,
            AddressModeW = SamplerAddressMode.Repeat,
            AnisotropyEnable = true,
            MaxAnisotropy = 16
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

            // Determine correct pipeline stages and access masks depending on transition state
            PipelineStageFlags sourceStage = PipelineStageFlags.AllCommandsBit;
            PipelineStageFlags destinationStage = PipelineStageFlags.AllCommandsBit;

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

            _vk.CmdPipelineBarrier(
                cmdBuffer,
                sourceStage,
                destinationStage,
                0,
                0, null,
                0, null,
                1, &barrier
            );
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

            _vk.CmdCopyBufferToImage(
                cmdBuffer,
                buffer,
                image,
                ImageLayout.TransferDstOptimal,
                1,
                &region
            );
        });
    }

    public unsafe VulkanTextureAsset CreateStorageTexture(uint width, uint height, Format format = Format.R16G16B16A16Sfloat)
    {
        // 1. Create Storage Image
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

        // 2. Allocate Device Local Memory
        MemoryAllocateInfo allocInfo = new()
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReqs.Size,
            MemoryTypeIndex = FindMemoryType(memReqs.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };

        _vk.AllocateMemory(_device, &allocInfo, null, out DeviceMemory textureMemory);
        _vk.BindImageMemory(_device, textureImage, textureMemory, 0);

        // 3. Create Image View
        ImageViewCreateInfo viewInfo = new()
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = textureImage,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        _vk.CreateImageView(_device, &viewInfo, null, out ImageView imageView);

        // 4. Create Linear Sampler for Smooth Interpolation
        SamplerCreateInfo samplerInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            AnisotropyEnable = false,
            MaxAnisotropy = 1.0f
        };

        _vk.CreateSampler(_device, &samplerInfo, null, out Sampler sampler);

        return new VulkanTextureAsset(_vk, _device, textureImage, textureMemory, imageView, sampler);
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
}