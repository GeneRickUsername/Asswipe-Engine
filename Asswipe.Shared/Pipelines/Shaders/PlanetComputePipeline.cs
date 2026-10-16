using System.Runtime.InteropServices;
using Asswipe.Engine;
using Asswipe.Shared.Graphics;
using Asswipe.Shared.Graphics.Buffers;
using Asswipe.Shared.Graphics.Vulkan;
using Asswipe.Shared.Managers;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;

namespace Asswipe.Shared.Pipelines.Shaders;

[StructLayout(LayoutKind.Sequential)]
public struct ComputePushConstants
{
    public uint Width;
    public uint Height;
    public float WaterLevelRatio;
    public uint NumPlates;
    public uint NumCells;
}

public unsafe class PlanetComputePipeline : EngineClass, IDisposable
{
    private readonly VulkanContext _vulkan;
    private readonly VulkanBufferManager _bufferManager;
    private readonly VulkanTextureManager _textureManager;

    public DescriptorSetLayout ComputeSetLayout { get; private set; }
    public PipelineLayout PipelineLayout { get; private set; }

    // Pipelines for the multi-stage compute process
    public Pipeline PlateAssignmentPipeline { get; private set; }
    public Pipeline TectonicBakePipeline { get; private set; }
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

        // 1. Descriptor Set Layout:
        // Binding 0: StorageBuffer (TectonicPoint[])
        // Binding 1: StorageBuffer (PlateCell[])
        // Binding 2: StorageImage  (Raw Height Output)
        // Binding 3: StorageImage  (Eroded Height Output)
        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[4];
        bindings[0] = new DescriptorSetLayoutBinding(0, DescriptorType.StorageBuffer, 1, ShaderStageFlags.ComputeBit, null);
        bindings[1] = new DescriptorSetLayoutBinding(1, DescriptorType.StorageBuffer, 1, ShaderStageFlags.ComputeBit, null);
        bindings[2] = new DescriptorSetLayoutBinding(2, DescriptorType.StorageImage, 1, ShaderStageFlags.ComputeBit, null);
        bindings[3] = new DescriptorSetLayoutBinding(3, DescriptorType.StorageImage, 1, ShaderStageFlags.ComputeBit, null);

        DescriptorSetLayoutCreateInfo layoutInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 4,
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

        // 3. Runtime Shader Compilation & Pipeline Creation
        using var compiler = new RuntimeShaderCompiler();
        byte[] assignmentComp = compiler.LoadShaderFromFile("Assets/Shaders/PlateAssignment.glsl", ShaderKind.ComputeShader);
        byte[] tectonicBakeComp = compiler.LoadShaderFromFile("Assets/Shaders/TectonicBake.glsl", ShaderKind.ComputeShader);
        byte[] erosionFilterComp = compiler.LoadShaderFromFile("Assets/Shaders/ErosionFilter.glsl", ShaderKind.ComputeShader);

        PlateAssignmentPipeline = CreateComputePipeline(assignmentComp);
        TectonicBakePipeline = CreateComputePipeline(tectonicBakeComp);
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

    public unsafe (VulkanTextureAsset RawHeightTex, VulkanTextureAsset ErodedHeightTex) ExecutePipeline(
        TectonicPoint[] plates,
        PlateCell[] cells,
        float waterLevel,
        uint width,
        uint height)
    {
        var vk = _vulkan.Vk;
        var device = _vulkan.Device;

        // 1. Allocate GPU Buffer for Major Tectonic Points
        ulong platesBufferSize = (ulong)(sizeof(TectonicPoint) * plates.Length);
        VulkanBuffer platesBuffer = _bufferManager.CreateBuffer(
            platesBufferSize,
            BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        fixed (TectonicPoint* pPlates = plates)
        {
            System.Buffer.MemoryCopy(pPlates, platesBuffer.MappedPtr, platesBufferSize, platesBufferSize);
        }

        // 2. Allocate GPU Buffer for Sub-sampled Plate Cells
        ulong cellsBufferSize = (ulong)(sizeof(PlateCell) * cells.Length);
        VulkanBuffer cellsBuffer = _bufferManager.CreateBuffer(
            cellsBufferSize,
            BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        fixed (PlateCell* pCells = cells)
        {
            System.Buffer.MemoryCopy(pCells, cellsBuffer.MappedPtr, cellsBufferSize, cellsBufferSize);
        }

        // 3. Allocate Output Storage Textures
        VulkanTextureAsset rawHeightTex = _textureManager.CreateStorageTexture(width, height, Format.R16G16B16A16Sfloat);
        VulkanTextureAsset erodedHeightTex = _textureManager.CreateStorageTexture(width, height, Format.R16G16B16A16Sfloat);

        // 4. Descriptor Set Allocation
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
            throw new Exception("Failed to allocate compute descriptor set!");

        // Set up descriptor infos
        DescriptorBufferInfo platesBufferInfo = new() { Buffer = platesBuffer.Handle, Offset = 0, Range = platesBufferSize };
        DescriptorBufferInfo cellsBufferInfo = new() { Buffer = cellsBuffer.Handle, Offset = 0, Range = cellsBufferSize };
        DescriptorImageInfo rawImageInfo = new() { ImageView = rawHeightTex.ImageView, ImageLayout = ImageLayout.General };
        DescriptorImageInfo erodedImageInfo = new() { ImageView = erodedHeightTex.ImageView, ImageLayout = ImageLayout.General };

        WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[4];
        writes[0] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = descriptorSet, DstBinding = 0, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &platesBufferInfo };
        writes[1] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = descriptorSet, DstBinding = 1, DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &cellsBufferInfo };
        writes[2] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = descriptorSet, DstBinding = 2, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &rawImageInfo };
        writes[3] = new WriteDescriptorSet { SType = StructureType.WriteDescriptorSet, DstSet = descriptorSet, DstBinding = 3, DescriptorCount = 1, DescriptorType = DescriptorType.StorageImage, PImageInfo = &erodedImageInfo };

        vk.UpdateDescriptorSets(device, 4, writes, 0, null);

        // 5. Begin Command Buffer Dispatch
        CommandBuffer cmd = _bufferManager.BeginSingleTimeCommands();

        TransitionStorageImage(cmd, rawHeightTex.Image, ImageLayout.Undefined, ImageLayout.General);
        TransitionStorageImage(cmd, erodedHeightTex.Image, ImageLayout.Undefined, ImageLayout.General);

        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, PipelineLayout, 0, 1, &descriptorSet, 0, null);

        ComputePushConstants pushConstants = new()
        {
            Width = width,
            Height = height,
            WaterLevelRatio = waterLevel,
            NumPlates = (uint)plates.Length,
            NumCells = (uint)cells.Length
        };
        vk.CmdPushConstants(cmd, PipelineLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(ComputePushConstants), &pushConstants);

        // --- Pass 1: Plate Cell Assignment ---
        // Runs per cell (e.g., 1000 items with local size 64)
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, PlateAssignmentPipeline);
        vk.CmdDispatch(cmd, ((uint)cells.Length + 63) / 64, 1, 1);

        // Barrier: Wait for Pass 1 to finish writing to the Cell SSBO before Pass 2 reads it
        BufferMemoryBarrier cellBufferBarrier = new()
        {
            SType = StructureType.BufferMemoryBarrier,
            SrcAccessMask = AccessFlags.ShaderWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Buffer = cellsBuffer.Handle,
            Offset = 0,
            Size = cellsBufferSize
        };

        vk.CmdPipelineBarrier(
            cmd,
            PipelineStageFlags.ComputeShaderBit,
            PipelineStageFlags.ComputeShaderBit,
            0,
            0, null,
            1, &cellBufferBarrier,
            0, null
        );

        // --- Pass 2: Tectonic Heightmap Bake ---
        // Runs per heightmap pixel
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, TectonicBakePipeline);
        vk.CmdDispatch(cmd, (width + 15) / 16, (height + 15) / 16, 1);

        // Barrier: Wait for Pass 2 to write to Raw Heightmap Image before Pass 3 reads it
        ImageMemoryBarrier rawImageBarrier = new()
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
            1, &rawImageBarrier
        );

        // --- Pass 3: Erosion Filter ---
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, ErosionPipeline);
        vk.CmdDispatch(cmd, (width + 15) / 16, (height + 15) / 16, 1);

        // Transition outputs to ShaderReadOnlyOptimal for graphics rendering
        TransitionStorageImage(cmd, rawHeightTex.Image, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);
        TransitionStorageImage(cmd, erodedHeightTex.Image, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal);

        _bufferManager.EndSingleTimeCommands(cmd);

        // Dispose temporary staging SSBOs
        platesBuffer.Dispose();
        cellsBuffer.Dispose();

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

        vk.DestroyPipeline(device, PlateAssignmentPipeline, null);
        vk.DestroyPipeline(device, TectonicBakePipeline, null);
        vk.DestroyPipeline(device, ErosionPipeline, null);
        vk.DestroyPipelineLayout(device, PipelineLayout, null);
        vk.DestroyDescriptorSetLayout(device, ComputeSetLayout, null);
    }
}