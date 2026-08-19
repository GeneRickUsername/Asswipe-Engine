using Silk.NET.Vulkan;

namespace Asswipe.Engine.Graphics.Vulkan;

public static class VulkanPipelineFactory
{
    // Set 0: G-Buffer Samplers + Light Uniform Data + Material ID Specular LUT
    public static unsafe DescriptorSetLayout CreateDeferredLightingDescriptorSetLayout(Vk vk, Device device)
    {
        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[6];

        // 0: RT0 (Albedo + Decal Mask)
        bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 1: RT1 (Normals + Cubemap Mask)
        bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 2: RT2 (Roughness, Opacity, Material ID, Specular Intensity)
        bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 3: Native Depth
        bindings[3] = new DescriptorSetLayoutBinding { Binding = 3, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 4: Light Data UBO
        bindings[4] = new DescriptorSetLayoutBinding { Binding = 4, DescriptorType = DescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 5: Material Specular LUT UBO/SSBO (256 Entries for 8-bit Material IDs)
        bindings[5] = new DescriptorSetLayoutBinding { Binding = 5, DescriptorType = DescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };

        DescriptorSetLayoutCreateInfo createInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 6,
            PBindings = bindings
        };

        if (vk.CreateDescriptorSetLayout(device, &createInfo, null, out var layout) != Result.Success)
            throw new Exception("[FoxPipelineFactory] Failed to create Deferred SetLayout.");

        return layout;
    }

    // Set 1: G-Buffer Base Pass Textures (Bayer Matrix, Material Textures)
    public static unsafe DescriptorSetLayout CreateGBufferMaterialDescriptorSetLayout(Vk vk, Device device)
    {
        DescriptorSetLayoutBinding* bindings = stackalloc DescriptorSetLayoutBinding[3];

        // 0: Diffuse / Albedo Map
        bindings[0] = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 1: Normal Map
        bindings[1] = new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        // 2: 8x8 Bayer Matrix Dither Texture
        bindings[2] = new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };

        DescriptorSetLayoutCreateInfo createInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 3,
            PBindings = bindings
        };

        if (vk.CreateDescriptorSetLayout(device, &createInfo, null, out var layout) != Result.Success)
            throw new Exception("[FoxPipelineFactory] Failed to create Material SetLayout.");

        return layout;
    }

    public static unsafe DescriptorSetLayout CreateEmptyDescriptorSetLayout(Vk vk, Device device)
    {
        DescriptorSetLayoutCreateInfo createInfo = new()
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 0,
            PBindings = null
        };

        if (vk.CreateDescriptorSetLayout(device, &createInfo, null, out var layout) != Result.Success)
            throw new Exception("[FoxPipelineFactory] Failed to create empty SetLayout.");

        return layout;
    }
}