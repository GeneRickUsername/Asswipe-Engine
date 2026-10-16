using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct ShadowPushConstants
{
    public Matrix4x4 LightViewProj;
    public Matrix4x4 ModelMatrix;
}
