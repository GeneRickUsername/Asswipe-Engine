using Asswipe.Shared.YAML;
using Silk.NET.Vulkan;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes;

public class DescriptorBindingConfig
{
    public uint Binding;
    public string DescriptorType = "CombinedImageSampler"; // "CombinedImageSampler", "StorageBuffer", etc.
    public uint Count = 1;

    [YamlIgnore]
    public ShaderStageFlags StageFlags = ShaderStageFlags.FragmentBit;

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

