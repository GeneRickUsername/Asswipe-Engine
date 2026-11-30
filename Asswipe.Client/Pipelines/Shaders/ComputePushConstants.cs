using System.Runtime.InteropServices;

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

