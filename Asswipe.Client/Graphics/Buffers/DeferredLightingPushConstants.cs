using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

/// <summary>Push constants of deferred_lighting.frag (128 bytes, the guaranteed minimum).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct DeferredLightingPushConstants
{
    /// <summary>From the picture to places measured from the camera.</summary>
    public Matrix4x4 InvViewProj;
    public Vector4 CameraView;      // xyz camera position
    /// <summary>xyz camera forward (unit), w = this frame's region of the light cluster buffer.</summary>
    public Vector4 CameraForward;
    /// <summary>x = depth slices / ln(far / near), y = cluster near plane (m), z = 1 when the live probes are on, w unused.</summary>
    public Vector4 ClusterParams;
    /// <summary>rgb = ambient used outside the radiance cascade volume (and when the cascades are off), w = exposure (linear scale).</summary>
    public Vector4 AmbientFallback;
}
