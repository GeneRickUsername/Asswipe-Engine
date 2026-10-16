using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct GpuLightProbeData
{
    public Vector4 Position;

    // 9 RGB coefficients padded to 16 bytes each
    public Vector4 L0_0;
    public Vector4 L1_m1, L1_0, L1_p1;
    public Vector4 L2_m2, L2_m1, L2_0, L2_p1, L2_p2;
}
