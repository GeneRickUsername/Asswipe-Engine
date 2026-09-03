using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Engine.Components.Graphics;

namespace Asswipe.Engine.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct DeferredLightingPushConstants
{
    public Matrix4x4 InvViewProj;
    public Vector4 CameraView;
    public Vector4 CascadeGridParams0;
    public Vector4 CascadeGridParams1;
    public Vector4 CascadeGridParams2;
}