using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct DeferredLightingPushConstants
{
    public Matrix4x4 InvViewProj;
    public Vector4 CameraView;
    public Vector4 CascadeGridParams0;
    public Vector4 CascadeGridParams1;
    public Vector4 CascadeGridParams2;
}
