using Asswipe.Engine.Prototypes;
using Asswipe.Engine.YAML;
using Silk.NET.Vulkan;
using YamlDotNet.Serialization;

namespace Asswipe.Engine.Graphics.Pipelines;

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
    public ShaderStageFlags PushConstantStages { get; set; } = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;
}