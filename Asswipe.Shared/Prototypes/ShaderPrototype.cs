using Asswipe.Shared.YAML;
using Silk.NET.Vulkan;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes;

public class ShaderPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public string VertexShaderPath { get; set; } = string.Empty;
    public string FragmentShaderPath { get; set; } = string.Empty;

    // Rasterizer States
    public CullModeFlags CullMode { get; set; } = CullModeFlags.BackBit;
    public PolygonMode PolygonMode { get; set; } = PolygonMode.Fill;

    // Depth & Blend States
    public bool DepthTest { get; set; } = true;
    public bool DepthWrite { get; set; } = true;
    public CompareOp DepthCompareOp { get; set; } = CompareOp.Less;
    public bool BlendEnable { get; set; } = false;
    public bool AdditiveBlend { get; set; } = false;

    // Push Constants
    public uint PushConstantSize { get; set; } = 128;
    
    [YamlIgnore]
    public ShaderStageFlags PushStages { get; set; } = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

    [YamlMember(Alias = "pushStages")]
    public string PushStagesString
    {
        get => PushStages.ToString();
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                PushStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;
                return;
            }

            // Split by pipe '|', trim whitespaces, and parse each flag combination
            ShaderStageFlags flags = 0;
            var parts = value.Split('|');
            foreach (var part in parts)
            {
                if (Enum.TryParse<ShaderStageFlags>(part.Trim(), true, out var parsedFlag))
                {
                    flags |= parsedFlag;
                }
            }
            PushStages = flags;
        }
    }

    // Pipeline Attachment & Layout Metadata
    public List<string> ColorFormats { get; set; } = new() { "R8G8B8A8Unorm" };
    public string DepthFormat { get; set; } = "DeviceDefault"; // "DeviceDefault", "None", or specific format name
    public List<string> DescriptorLayouts { get; set; } = new();
    public ShaderTypeProcess ShaderType { get; set; } = ShaderTypeProcess.GBuffer;
}

public enum ShaderTypeProcess : byte
{
    GBuffer,
    PostProcess,
}
