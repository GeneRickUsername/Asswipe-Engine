using Asswipe.Shared.YAML;
using Silk.NET.Vulkan;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes;

public class ShaderPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public string VertexShaderPath = string.Empty;
    public string FragmentShaderPath = string.Empty;

    // Rasterizer States
    public CullModeFlags CullMode = CullModeFlags.BackBit;
    public PolygonMode PolygonMode = PolygonMode.Fill;

    // Depth & Blend States
    public bool DepthTest = true;
    public bool DepthWrite = true;
    public CompareOp DepthCompareOp = CompareOp.Less;
    public bool BlendEnable = false;
    public bool AdditiveBlend = false;

    /// <summary>
    /// Per colour attachment write mask, in <see cref="ColorFormats"/> order: any of the letters R, G, B, A, or "None".
    /// Empty (the default) or a missing entry writes RGBA. Lets a pass blend into one g-buffer target and leave the
    /// others alone (particles write only the albedo).
    /// </summary>
    public List<string> ColorWriteMasks = new();

    // Push Constants
    public uint PushConstantSize = 128;

    [YamlIgnore]
    public ShaderStageFlags PushStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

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
    public List<string> ColorFormats = new() { "R8G8B8A8Unorm" };
    public string DepthFormat = "DeviceDefault"; // "DeviceDefault", "None", or specific format name
    public List<string> DescriptorLayouts = new();
    public ShaderTypeProcess ShaderType = ShaderTypeProcess.GBuffer;

    /// <summary>
    /// Vertex input layout: "Mesh" (default 3D Vertex), "Ui" (screen-space UiVertex) or "None" (no vertex buffer).
    /// </summary>
    public string VertexLayout = "Mesh";
}


