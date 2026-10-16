using System.Numerics;
using System.Runtime.InteropServices;

using Asswipe.Engine;
using Asswipe.Shared.Graphics.Buffers;
using Asswipe.Shared.Graphics.Vulkan;
using Asswipe.Shared.Managers;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;
using Buffer = Silk.NET.Vulkan.Buffer;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Passes;

public sealed partial class VulkanRenderPass : EngineClass, IDisposable
{
    [Dependency] private PrototypeManager _proto = default!;
    [Dependency] private VulkanContext _vulkan = default!;
    [Dependency] private VulkanBufferManager _buffer = default!;
    [Dependency] private VulkanPipelineManager _pipeline = default!;

    private Vk _vk => _vulkan.Vk;
    private Device _device => _vulkan.Device;
    private PhysicalDevice _physicalDevice => _vulkan.PhysicalDevice;

    public List<VulkanRenderTarget> ColorTargets { get; private set; } = new();
    public VulkanDepthTarget DepthTarget { get; private set; } = null!;
    public Sampler TargetSampler { get; private set; }

    public VulkanBuffer InstanceSsbo { get; private set; } = null!;
    public VulkanBuffer GlobalBoneSsbo { get; private set; } = null!;

    private DescriptorPool _descriptorPool;
    private readonly Dictionary<string, DescriptorSet> _descriptorSets = new();

    // Semantic resource registry (keyed by semantic name or type, e.g., "GBufferRT0", "InstanceSSBO")
    private readonly Dictionary<string, object> _resourceRegistry = new();
    public VulkanRenderTarget GetColorTarget(int index) => ColorTargets[index];
    public VulkanRenderTarget GBufferRT0 => ColorTargets.Count > 0 ? ColorTargets[0] : null!;
    public VulkanRenderTarget GBufferRT1 => ColorTargets.Count > 1 ? ColorTargets[1] : null!;
    public VulkanRenderTarget GBufferRT2 => ColorTargets.Count > 2 ? ColorTargets[2] : null!;

    public VulkanRenderPass(Vk vk, Device device, PhysicalDevice physicalDevice, VulkanBufferManager bufferManager)
    {
        CreateSampler();
        CreateDefaultBuffers();
    }

    private unsafe void CreateSampler()
    {
        SamplerCreateInfo samplerInfo = new()
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Nearest,
            MinFilter = Filter.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MipmapMode = SamplerMipmapMode.Nearest
        };

        if (_vk.CreateSampler(_device, &samplerInfo, null, out var sampler) != Result.Success)
            throw new Exception("[VulkanRenderPass] Failed to create target sampler!");

        TargetSampler = sampler;
    }

    private void CreateDefaultBuffers()
    {
        InstanceSsbo = _buffer.CreateBuffer(
            size: 4096 * (ulong)Marshal.SizeOf<InstanceData>(),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        GlobalBoneSsbo = _buffer.CreateBuffer(
            size: 10000 * (ulong)Marshal.SizeOf<Matrix4x4>(),
            usage: BufferUsageFlags.StorageBufferBit,
            properties: MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit
        );

        // Register default engine buffers semantically
        RegisterResource("InstanceSSBO", InstanceSsbo);
        RegisterResource("GlobalBoneSSBO", GlobalBoneSsbo);
    }

    /// <summary>
    /// Registers any engine resource semantically so prototypes can bind to it automatically.
    /// </summary>
    public void RegisterResource(string semanticKey, object resource)
    {
        _resourceRegistry[semanticKey] = resource;
    }

    /// <summary>
    /// Automatically allocates descriptor sets for all loaded ShaderPrototypes and their referenced DescriptorSetPrototypes.
    /// </summary>
    public unsafe void InitializePoolAndAllocateSets()
    {
        if (!_proto._dataPrototypes.TryGetValue(typeof(ShaderPrototype), out var shaderDict))
            return;

        if (!_proto._dataPrototypes.TryGetValue(typeof(DescriptorSetPrototype), out var protoDict))
            return;

        // Calculate pool sizes dynamically based on YAML definitions
        uint samplerCount = 0, storageCount = 0, uniformCount = 0, accelCount = 0;

        foreach (var (_, protoObj) in protoDict)
        {
            if (protoObj is not DescriptorSetPrototype setProto) continue;
            foreach (var b in setProto.Bindings)
            {
                if (b.DescriptorType.Contains("Sampler", StringComparison.OrdinalIgnoreCase)) samplerCount++;
                else if (b.DescriptorType.Contains("StorageBuffer", StringComparison.OrdinalIgnoreCase)) storageCount++;
                else if (b.DescriptorType.Contains("UniformBuffer", StringComparison.OrdinalIgnoreCase)) uniformCount++;
                else if (b.DescriptorType.Contains("AccelerationStructure", StringComparison.OrdinalIgnoreCase)) accelCount++;
            }
        }

        DescriptorPoolSize* poolSizes = stackalloc DescriptorPoolSize[4];
        poolSizes[0] = new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = Math.Max(samplerCount, 16) };
        poolSizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = Math.Max(storageCount, 16) };
        poolSizes[2] = new DescriptorPoolSize { Type = DescriptorType.UniformBuffer, DescriptorCount = Math.Max(uniformCount, 8) };
        poolSizes[3] = new DescriptorPoolSize { Type = DescriptorType.AccelerationStructureKhr, DescriptorCount = Math.Max(accelCount, 4) };

        DescriptorPoolCreateInfo poolInfo = new()
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            Flags = DescriptorPoolCreateFlags.FreeDescriptorSetBit,
            MaxSets = (uint)protoDict.Count,
            PoolSizeCount = 4,
            PPoolSizes = poolSizes
        };

        if (_vk.CreateDescriptorPool(_device, &poolInfo, null, out var pool) != Result.Success)
            throw new Exception("[VulkanRenderPass] Failed to create unified descriptor pool!");

        _descriptorPool = pool;

        // Allocate one descriptor set per unique layout referenced by your ShaderPrototypes
        foreach (var (_, protoObj) in shaderDict)
        {
            if (protoObj is not ShaderPrototype shaderProto) continue;

            foreach (var layoutName in shaderProto.DescriptorLayouts)
            {
                if (_descriptorSets.ContainsKey(layoutName)) continue;
                if (!_pipeline.CompileDescriptorSetPrototypes().TryGetValue(layoutName, out var layout)) continue;

                DescriptorSetLayout currentLayout = layout;
                DescriptorSetAllocateInfo allocInfo = new()
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _descriptorPool,
                    DescriptorSetCount = 1,
                    PSetLayouts = &currentLayout
                };

                if (_vk.AllocateDescriptorSets(_device, &allocInfo, out var set) != Result.Success)
                    throw new Exception($"[VulkanRenderPass] Failed to allocate descriptor set for layout '{layoutName}'!");

                _descriptorSets[layoutName] = set;
            }
        }
    }

    public DescriptorSet GetDescriptorSet(string layoutName)
    {
        if (_descriptorSets.TryGetValue(layoutName, out var set))
            return set;

        throw new KeyNotFoundException($"[VulkanRenderPass] Descriptor set for layout '{layoutName}' not found.");
    }

    /// <summary>
    /// Fully automated, non-hardcoded update that traverses ShaderPrototypes -> DescriptorSetPrototypes -> Bindings -> Registry.
    /// Precisely counts and allocates exact stack memory per descriptor category.
    /// </summary>
    public unsafe void UpdateAllDescriptors()
    {
        if (!_proto._dataPrototypes.TryGetValue(typeof(ShaderPrototype), out var shaderDict)) return;
        if (!_proto._dataPrototypes.TryGetValue(typeof(DescriptorSetPrototype), out var protoDict)) return;

        var protoMap = protoDict.ToDictionary(kv => kv.Key.ToString(), kv => (DescriptorSetPrototype)kv.Value);

        foreach (var (_, shaderObj) in shaderDict)
        {
            if (shaderObj is not ShaderPrototype shaderProto) continue;

            foreach (var layoutName in shaderProto.DescriptorLayouts)
            {
                if (!_descriptorSets.TryGetValue(layoutName, out var targetSet) || targetSet.Handle == 0)
                    continue;

                if (!protoMap.TryGetValue(layoutName, out var setProto))
                    continue;

                var bindings = setProto.Bindings;
                int totalBindings = bindings.Count;
                if (totalBindings == 0) continue;

                // Pass 1: Count exact requirements per descriptor category
                int imageCount = 0;
                int bufferCount = 0;
                int accelCount = 0;

                for (int i = 0; i < totalBindings; i++)
                {
                    var bindingCfg = bindings[i];
                    string semanticKey = $"{layoutName}_Binding_{bindingCfg.Binding}";

                    if (!_resourceRegistry.TryGetValue(semanticKey, out var resource))
                    {
                        // Fallback semantic mapping based on layout and binding type
                        semanticKey = bindingCfg.DescriptorType switch
                        {
                            "CombinedImageSampler" => $"RenderTarget_{bindingCfg.Binding}",
                            "StorageBuffer" => bindingCfg.Binding == 0 && layoutName == "skinning" ? "InstanceSSBO" : $"Buffer_{layoutName}_{bindingCfg.Binding}",
                            "UniformBuffer" => $"Buffer_{layoutName}_{bindingCfg.Binding}",
                            "AccelerationStructureKhr" => "SceneTLAS",
                            _ => string.Empty
                        };

                        if (string.IsNullOrEmpty(semanticKey) || !_resourceRegistry.TryGetValue(semanticKey, out resource))
                            continue;
                    }

                    if (!Enum.TryParse<DescriptorType>(bindingCfg.DescriptorType, true, out var vkType))
                        continue;

                    if (vkType == DescriptorType.CombinedImageSampler && resource is (ImageView, Sampler, ImageLayout))
                    {
                        imageCount++;
                    }
                    else if ((vkType == DescriptorType.StorageBuffer || vkType == DescriptorType.UniformBuffer) && (resource is VulkanBuffer || resource is Buffer || resource is (Buffer, ulong)))
                    {
                        bufferCount++;
                    }
                    else if (vkType == DescriptorType.AccelerationStructureKhr && resource is VulkanTLAS)
                    {
                        accelCount++;
                    }
                }

                int totalWrites = imageCount + bufferCount + accelCount;
                if (totalWrites == 0) continue;

                // Allocate precise stack memory strictly based on category counts AFTER counting completes
                WriteDescriptorSet* writes = stackalloc WriteDescriptorSet[totalWrites];
                DescriptorImageInfo* imageInfos = stackalloc DescriptorImageInfo[imageCount > 0 ? imageCount : 1];
                DescriptorBufferInfo* bufferInfos = stackalloc DescriptorBufferInfo[bufferCount > 0 ? bufferCount : 1];
                WriteDescriptorSetAccelerationStructureKHR* accelInfos = stackalloc WriteDescriptorSetAccelerationStructureKHR[accelCount > 0 ? accelCount : 1];

                int writeIdx = 0;
                int imageIdx = 0;
                int bufferIdx = 0;
                int accelIdx = 0;

                // Pass 2: Populate descriptors using the exact pre-counted pointers
                for (int i = 0; i < totalBindings; i++)
                {
                    var bindingCfg = bindings[i];
                    string semanticKey = $"{layoutName}_Binding_{bindingCfg.Binding}";

                    if (!_resourceRegistry.TryGetValue(semanticKey, out var resource))
                    {
                        semanticKey = bindingCfg.DescriptorType switch
                        {
                            "CombinedImageSampler" => $"RenderTarget_{bindingCfg.Binding}",
                            "StorageBuffer" => bindingCfg.Binding == 0 && layoutName == "skinning" ? "InstanceSSBO" : $"Buffer_{layoutName}_{bindingCfg.Binding}",
                            "UniformBuffer" => $"Buffer_{layoutName}_{bindingCfg.Binding}",
                            "AccelerationStructureKhr" => "SceneTLAS",
                            _ => string.Empty
                        };

                        if (string.IsNullOrEmpty(semanticKey) || !_resourceRegistry.TryGetValue(semanticKey, out resource))
                            continue;
                    }

                    if (!Enum.TryParse<DescriptorType>(bindingCfg.DescriptorType, true, out var vkType))
                        continue;

                    writes[writeIdx] = new WriteDescriptorSet
                    {
                        SType = StructureType.WriteDescriptorSet,
                        DstSet = targetSet,
                        DstBinding = bindingCfg.Binding,
                        DescriptorCount = bindingCfg.Count,
                        DescriptorType = vkType
                    };

                    if (vkType == DescriptorType.CombinedImageSampler && resource is (ImageView imageView, Sampler sampler, ImageLayout layout))
                    {
                        imageInfos[imageIdx] = new DescriptorImageInfo { ImageView = imageView, Sampler = sampler, ImageLayout = layout };
                        writes[writeIdx].PImageInfo = &imageInfos[imageIdx];
                        imageIdx++;
                        writeIdx++;
                    }
                    else if (vkType == DescriptorType.StorageBuffer || vkType == DescriptorType.UniformBuffer)
                    {
                        Buffer buf = default;
                        ulong range = Vk.WholeSize;

                        if (resource is VulkanBuffer vBuf) buf = vBuf.Handle;
                        else if (resource is Buffer rawBuf) buf = rawBuf;
                        else if (resource is (Buffer rawBuffer, ulong customRange)) { buf = rawBuffer; range = customRange; }

                        bufferInfos[bufferIdx] = new DescriptorBufferInfo { Buffer = buf, Offset = 0, Range = range };
                        writes[writeIdx].PBufferInfo = &bufferInfos[bufferIdx];
                        bufferIdx++;
                        writeIdx++;
                    }
                    else if (vkType == DescriptorType.AccelerationStructureKhr && resource is VulkanTLAS tlas)
                    {
                        var accelHandle = tlas.Handle;
                        accelInfos[accelIdx] = new WriteDescriptorSetAccelerationStructureKHR
                        {
                            SType = StructureType.WriteDescriptorSetAccelerationStructureKhr,
                            AccelerationStructureCount = 1,
                            PAccelerationStructures = &accelHandle
                        };
                        writes[writeIdx].PNext = &accelInfos[accelIdx];
                        accelIdx++;
                        writeIdx++;
                    }
                }

                if (writeIdx > 0)
                {
                    _vk.UpdateDescriptorSets(_device, (uint)writeIdx, writes, 0, null);
                }
            }
        }
    }

    /// <summary>
    /// Dedicated function specifically for handling swapchain / framebuffer resizes.
    /// Re-allocates render targets and depth buffers to match the new screen dimensions.
    /// </summary>
    public unsafe void ResizeScreenTargets(Extent2D extent, Format depthFormat, Buffer probeBuffer, Buffer lightBuffer, ulong lightBufferSize, Buffer countsBuffer, ulong countsBufferSize)
    {
        var colorFormats = new List<Format> { Format.R8G8B8A8Unorm, Format.R8G8B8A8Unorm, Format.R8G8B8A8Unorm };
        foreach (var target in ColorTargets) target.Dispose();
        ColorTargets.Clear();
        DepthTarget?.Dispose();

        if (depthFormat != Format.Undefined)
        {
            DepthTarget = new VulkanDepthTarget(_vk, _device, _physicalDevice, extent, depthFormat);
        }

        for (int i = 0; i < colorFormats.Count; i++)
        {
            var target = new VulkanRenderTarget(_vk, _device, _physicalDevice, extent, colorFormats[i]);
            ColorTargets.Add(target);
            RegisterResource($"RenderTarget_{i}", (target.ImageView, TargetSampler, ImageLayout.ShaderReadOnlyOptimal));
        }

        if (DepthTarget != null)
        {
            RegisterResource($"RenderTarget_3", (DepthTarget.ImageView, TargetSampler, ImageLayout.ShaderReadOnlyOptimal));
        }
    }

    public unsafe void Dispose()
    {
        if (TargetSampler.Handle != 0) _vk.DestroySampler(_device, TargetSampler, null);
        if (_descriptorPool.Handle != 0) _vk.DestroyDescriptorPool(_device, _descriptorPool, null);

        foreach (var target in ColorTargets) target.Dispose();
        DepthTarget?.Dispose();

        InstanceSsbo?.Dispose();
        GlobalBoneSsbo?.Dispose();
    }
}
