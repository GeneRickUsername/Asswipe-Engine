using Silk.NET.Vulkan;

public unsafe readonly struct ShaderModuleHandle : IDisposable
{
    private readonly Vk _vk;
    private readonly Device _device;
    public ShaderModule Value { get; }

    public ShaderModuleHandle(Vk vk, Device device, ShaderModule module)
    {
        _vk = vk;
        _device = device;
        Value = module;
    }

    public void Dispose() => _vk.DestroyShaderModule(_device, Value, null);
}
