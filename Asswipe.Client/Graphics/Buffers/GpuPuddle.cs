using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

/// <summary>One patch of liquid for the puddle and pool shaders (std430, 128 bytes; Puddle in glob.glsl).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuPuddle
{
    public Vector4 CenterReach; // xyz centre on its surface, measured from a point near the camera, w how far its field reaches (m)
    public Vector4 Color;       // linear RGBA: the fluids' colours mixed by volume
    public Vector4 Params;      // xy where it lies on its surface (m, for the noise), z roughness, w specular
    public Vector4 NormalDepth; // xyz away from the surface (world), w how deep its liquid is (m)
    public Vector4 Along;       // xyz a direction along the surface (world), w 1 for a drop that just landed
    public NearSteps Near;      // the patches whose field meets its own, as steps from its own index; 0 ends the list

    public readonly Vector3 Center => new(CenterReach.X, CenterReach.Y, CenterReach.Z);
    public readonly Vector3 Normal => new(NormalDepth.X, NormalDepth.Y, NormalDepth.Z);
    public readonly float Reach => CenterReach.W;
    public readonly float Depth => NormalDepth.W;

    [InlineArray(Count)]
    public struct NearSteps
    {
        public const int Count = 12;
        private int _first;
    }
}
