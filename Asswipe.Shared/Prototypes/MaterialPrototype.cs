using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes;

public class MaterialPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    [YamlMember(Alias = "shader")]
    public string ShaderId = string.Empty;

    public List<ProtoId<DescriptorSetPrototype>> DescriptorSetLayouts = new();
}