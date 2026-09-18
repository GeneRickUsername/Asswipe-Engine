using System.Runtime.InteropServices;
using Asswipe.Engine.Graphics;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Managers;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Engine.Pipelines.Shaders;

[StructLayout(LayoutKind.Sequential)]
public struct ComputePushConstants
{
    public uint Width;
    public uint Height;
    public float WaterLevelRatio;
    public uint NumTectonicPoints;
}

public unsafe class PlanetComputePipeline : EngineClass, IDisposable
{
    private readonly VulkanContext _vulkan;
    private readonly VulkanBufferManager _bufferManager;
    private readonly VulkanTextureManager _textureManager;

    public DescriptorSetLayout ComputeSetLayout { get; private set; }
    public PipelineLayout PipelineLayout { get; private set; }
    public Pipeline TectonicPipeline { get; private set; }
    public Pipeline ErosionPipeline { get; private set; }

    public PlanetComputePipeline(
        VulkanContext vulkan,
        VulkanBufferManager bufferManager,
        VulkanTextureManager textureManager)
    {
        _vulkan = vulkan;
        _bufferManager = bufferManager;
        _textureManager = textureManager;

        InitComputePipelines();
    }

    private unsafe void InitComputePipelines()
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;

        // 1. Descriptor Set Layout (Binding 0: SSBO, Binding 1: Raw Image, Binding 2: Eroded Image)
        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[3];
        bindings[0] = new DescriptorSetLayoutBinding(0, DescriptorType.StorageBuffer, 1, ShaderStageFlags.ComputeBit, null);
        bindings[1] = new DescriptorSetLayoutBinding(1, DescriptorType.StorageImage, 1, ShaderStageFlags.ComputeBit, null);
        bindings[2] = new DescriptorSetLayoutBinding(2, DescriptorType.StorageImage, 1, ShaderStageFlags.ComputeBit, null);

        DescriptorSetLayoutCreateInfo layoutInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 3,
            PBindings = bindings
        };

        DescriptorSetLayout computeSetLayout;
        if (vk.CreateDescriptorSetLayout(device, &layoutInfo, null, &computeSetLayout) != Result.Success)
            throw new Exception("Failed to create compute descriptor set layout!");

        ComputeSetLayout = computeSetLayout;

        // 2. Push Constant Range & Pipeline Layout
        PushConstantRange pushConstant = new()
        {
            StageFlags = ShaderStageFlags.ComputeBit,
            Offset = 0,
            Size = (uint)sizeof(ComputePushConstants)
        };

        DescriptorSetLayout setLayout = ComputeSetLayout;

        PipelineLayoutCreateInfo pipelineLayoutInfo = new()
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushConstant
        };

        PipelineLayout pipelineLayout;
        if (vk.CreatePipelineLayout(device, &pipelineLayoutInfo, null, &pipelineLayout) != Result.Success)
            throw new Exception("Failed to create compute pipeline layout!");

        PipelineLayout = pipelineLayout;

        // 3. Runtime Compile Shaders & Create Pipelines
        using var compiler = new RuntimeShaderCompiler();
        byte[] tectonicBakeComp = compiler.LoadShaderFromFile("Assets/Shaders/TectonicBake.glsl", ShaderKind.ComputeShader);
        byte[] erosionFilterComp = compiler.LoadShaderFromFile("Assets/Shaders/ErosionFilter.glsl", ShaderKind.ComputeShader);

        TectonicPipeline = CreateComputePipeline(tectonicBakeComp);
        ErosionPipeline = CreateComputePipeline(erosionFilterComp);
    }

    private Pipeline CreateComputePipeline(byte[] spirvCode)
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;

        fixed (byte* pCode = spirvCode)
        {
            ShaderModuleCreateInfo moduleInfo = new()
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)spirvCode.Length,
                PCode = (uint*)pCode
            };

            if (vk.CreateShaderModule(device, &moduleInfo, null, out ShaderModule shaderModule) != Result.Success)
                throw new Exception("Failed to create compute shader module!");

            byte* entryPoint = (byte*)Marshal.StringToHGlobalAnsi("main");

            ComputePipelineCreateInfo pipelineInfo = new()
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Stage = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ComputeBit,
                    Module = shaderModule,
                    PName = entryPoint
                },
                Layout = PipelineLayout
            };

            Result result = vk.CreateComputePipelines(device, default, 1, &pipelineInfo, null, out Pipeline pipeline);

            Marshal.FreeHGlobal((IntPtr)entryPoint);
            vk.DestroyShaderModule(device, shaderModule, null);

            if (result != Result.Success)
                throw new Exception("Failed to create compute pipeline!");

            return pipeline;
        }
    }

    public unsafe (VulkanTextureAsset RawHeightTex, VulkanTextureAsset ErodedHeightTex) ExecutePipeline(TectonicPoint[] points, float waterLevel, uint width, uint height)
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;

        // 1. Allocate GPU Buffer for TectonicPoints
        ulong bufferSize = (ulong)(sizeof(TectonicPoint) * points.Length);
        VulkanBuffer pointBuffer = _bufferManager.CreateBuffer(
            bufferSize,
            BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        fixed (TectonicPoint* pPoints = points)
        {
            System.Buffer.MemoryCopy(pPoints, pointBuffer.MappedPtr, bufferSize, bufferSize);
        }

        // 2. Allocate Output Equirectangular Textures
        VulkanTextureAsset rawHeightTex = _textureManager.CreateStorageTexture(width, height, Format.R16G16B16A16Sfloat);
        VulkanTextureAsset erodedHeightTex = _textureManager.CreateStorageTexture(width, height, Format.R16G16B16A16Sfloat);

        // 3. Allocate Descriptor Set
        DescriptorSet descriptorSet;
        DescriptorSetLayout setLayout = ComputeSetLayout;
        DescriptorSetAllocateInfo allocInfo = new()
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _vulkan.DescriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &setLayout
        };

        if (vk.AllocateDescriptorSets(device, &allocInfo, &descriptorSet) != Result.Success)
        {
            throw new Exception("Failed to allocate compute descriptor set!");
        }

        // Update Descriptor Set Buffers/Images
        DescriptorBufferInfo bufferInfo = new()
        {
            Buffer = pointBuffer.Handle,
            Offset = 0,
            Range = bufferSize
        };

        DescriptorImageInfo rawImageInfo = new()
        {
            ImageView = rawHeightTex.ImageView,
            ImageLayout = ImageLayout.General
        };

        DescriptorImageInfo erodedImageInfo = new()
        {
            ImageView = erodedHeightTex.ImageView,
            ImageLayout = ImageLayout.General
        };

        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[3];
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = descriptorSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &bufferInfo
        };
        writes[1] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = descriptorSet,
            DstBinding = 1,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageImage,
            PImageInfo = &rawImageInfo
        };
        writes[2] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = descriptorSet,
            DstBinding = 2,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageImage,
            PImageInfo = &erodedImageInfo
        };

        vk.UpdateDescriptorSets(device, 3, writes, 0, null);

        // 4. Begin Command Buffer Dispatch
        CommandBuffer cmd = _bufferManager.BeginSingleTimeCommands();

        TransitionStorageImage(cmd, rawHeightTex.Image, ImageLayout.Undefined, ImageLayout.General);
        TransitionStorageImage(cmd, erodedHeightTex.Image, ImageLayout.Undefined, ImageLayout.General);
        // --- Pass 1: Tectonic Bake ---
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, TectonicPipeline);
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, PipelineLayout, 0, 1, &descriptorSet, 0, null);

        ComputePushConstants pushConstants = new()
        {
            Width = width,
            Height = height,
            WaterLevelRatio = waterLevel,
            NumTectonicPoints = (uint)points.Length
        };

        vk.CmdPushConstants(cmd, PipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(ComputePushConstants), &pushConstants);
        vk.CmdDispatch(cmd, (width + 15) / 16, (height + 15) / 16, 1);

        // Image Barrier between Pass 1 (Write to Raw) and Pass 2 (Read from Raw)
        ImageMemoryBarrier passBarrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.ShaderWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit,
            OldLayout = ImageLayout.General,
            NewLayout = ImageLayout.General,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = rawHeightTex.Image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1)
        };

        vk.CmdPipelineBarrier(
            cmd,
            PipelineStageFlags.ComputeShaderBit,
            PipelineStageFlags.ComputeShaderBit,
            0,
            0, null,
            0, null,
            1, &passBarrier
        );

        // --- Pass 2: Erosion Filter ---
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, ErosionPipeline);
        vk.CmdDispatch(cmd, (width + 15) / 16, (height + 15) / 16, 1);

        // Transition images to ShaderReadOnlyOptimal for sampling in main graphics pipeline
        TransitionStorageImage(cmd, rawHeightTex.Image, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);
        TransitionStorageImage(cmd, erodedHeightTex.Image, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);
        _bufferManager.EndSingleTimeCommands(cmd);

        // Clean up temporary GPU buffer
        pointBuffer.Dispose();

        return (rawHeightTex, erodedHeightTex);
    }

    private void TransitionStorageImage(CommandBuffer cmd, Image image, ImageLayout oldLayout, ImageLayout newLayout)
    {
        VulkanBarrierHelper.TransitionImageLayout(
            _vulkan.Vk,
            cmd,
            image,
            oldLayout,
            newLayout,
            ImageAspectFlags.ColorBit
        );
    }

    public void Dispose()
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;

        vk.DestroyPipeline(device, TectonicPipeline, null);
        vk.DestroyPipeline(device, ErosionPipeline, null);
        vk.DestroyPipelineLayout(device, PipelineLayout, null);
        vk.DestroyDescriptorSetLayout(device, ComputeSetLayout, null);
    }
}