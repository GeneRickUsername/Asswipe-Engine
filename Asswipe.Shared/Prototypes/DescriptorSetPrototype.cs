using Asswipe.Shared.YAML;
using Silk.NET.Vulkan;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes;

public class DescriptorSetPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public List<DescriptorBindingConfig> Bindings = new();
}


