using System.Numerics;

using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Graphics;

public struct LightProbeComponent : IComponent
{
    // 9 RGB coefficients padded to 16 bytes each
    public Vector4 L0_0;
    public Vector4 L1_m1, L1_0, L1_p1;
    public Vector4 L2_m2, L2_m1, L2_0, L2_p1, L2_p2;
}
