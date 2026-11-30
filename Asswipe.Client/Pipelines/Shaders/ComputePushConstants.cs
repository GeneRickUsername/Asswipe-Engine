using System.Runtime.InteropServices;
using Asswipe.Client.Graphics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Client.Graphics.Vulkan;
using Asswipe.Client.Managers;
using Asswipe.Engine;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Pipeline = Silk.NET.Vulkan.Pipeline;
using var compiler = new RuntimeShaderCompiler();

namespace Asswipe.Client.Pipelines.Shaders;

[StructLayout(LayoutKind.Sequential)]
public struct ComputePushConstants
{
    public uint Width;
    public uint Height;
    public float WaterLevelRatio;
    public uint NumPlates;
    public uint NumCells;
}

