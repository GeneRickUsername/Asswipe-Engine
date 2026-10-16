using Asswipe.Shared.YAML;
using Silk.NET.Vulkan;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes;

public class DescriptorSetPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public List<DescriptorBindingConfig> Bindings { get; set; } = new();
}

public class DescriptorBindingConfig
{
    public uint Binding { get; set; }
    public string DescriptorType { get; set; } = "CombinedImageSampler"; // "CombinedImageSampler", "StorageBuffer", etc.
    public uint Count { get; set; } = 1;

    [YamlIgnore]
    public ShaderStageFlags StageFlags { get; set; } = ShaderStageFlags.FragmentBit;

    [YamlMember(Alias = "stageFlags")]
    public string StageFlagsString
    {
        get => StageFlags.ToString();
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                StageFlags = ShaderStageFlags.FragmentBit;
                return;
            }

            ShaderStageFlags flags = 0;
            foreach (var part in value.Split('|'))
            {
                if (Enum.TryParse<ShaderStageFlags>(part.Trim(), true, out var parsed))
                    flags |= parsed;
            }
            StageFlags = flags;
        }
    }
}
