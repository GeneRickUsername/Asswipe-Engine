using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Components.Graphics;

namespace Asswipe.Client.Graphics.Buffers;

/// <summary>
/// std430 mirror of <c>MaterialSlot</c> in gbuffer.frag (64 bytes). One per <see cref="MaterialSlot"/> of every drawn
/// instance, written each frame into the material slot SSBO.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuMaterialSlot
{
    public Vector4 ColorA;   // rgb, a unused
    public Vector4 ColorB;   // rgb, a unused
    public Vector4 ColorC;   // rgb, a unused
    public Vector4 Params;   // x = dirty, y = damage, z = dirt, w = surface type (SurfaceMaterial as float)

    public static GpuMaterialSlot From(in MaterialSlot slot) => new()
    {
        ColorA = new Vector4(slot.ColorA, 1f),
        ColorB = new Vector4(slot.ColorB, 1f),
        ColorC = new Vector4(slot.ColorC, 1f),
        Params = new Vector4(Math.Clamp(slot.Dirty, 0f, 1f), Math.Clamp(slot.Damage, 0f, 1f), Math.Clamp(slot.Dirt, 0f, 1f), (float)slot.Type)
    };
}
