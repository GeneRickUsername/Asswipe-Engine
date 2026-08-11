using Silk.NET.Vulkan;

namespace Asswipe.Engine.Graphics;

public static class VulkanShaderLoader
{
    public static unsafe ShaderModule LoadShaderModule(Vk vk, Device device, string filePath)
    {
        byte[] shaderBytes = File.ReadAllBytes(filePath);
        fixed (byte* ptr = shaderBytes)
        {
            ShaderModuleCreateInfo createInfo = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)shaderBytes.Length,
                PCode = (uint*)ptr
            };

            vk.CreateShaderModule(device, &createInfo, null, out ShaderModule shaderModule);
            return shaderModule;
        }
    }
}