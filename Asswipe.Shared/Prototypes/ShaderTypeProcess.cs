using Asswipe.Shared.YAML;
using Silk.NET.Vulkan;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes;

public enum ShaderTypeProcess : byte
{
    GBuffer,
    PostProcess,
    Ui,
}

