using Asswipe.Shared.Components.Graphics;
using System.Numerics;
using System.Runtime.InteropServices;
using Asswipe.Client.Components.Graphics;

namespace Asswipe.Client.Graphics.Buffers;

/// <summary>
/// std430 mirror of <c>MaterialSlot</c> in gbuffer.frag (80 bytes). One per <see cref="MaterialSlot"/> of every drawn
/// instance, written each frame into the material slot SSBO.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuMaterialSlot
{
    public Vector4 ColorA;   // rgb, a = specular (RT2.G before dirt / wet / damage), from the surface lighting LUT
    public Vector4 ColorB;   // rgb, a = sub-surface translucency (RT2.A)
    public Vector4 ColorC;   // rgb, a = view-dependent roughness coefficient (RT1.A)
    public Vector4 Params;   // x = dirty, y = damage, z = dirt, w = surface type (SurfaceMaterial as float)
    public Vector4 Extra;    // x = glow, y = how glass bends light

    public static GpuMaterialSlot From(in MaterialSlot slot, SurfaceLightingLut.SurfaceDefaults surface) => new()
    {
        ColorA = new Vector4(slot.ColorA, surface.Specular),
        ColorB = new Vector4(slot.ColorB, surface.Translucency),
        ColorC = new Vector4(slot.ColorC, surface.ViewRoughness),
        Params = new Vector4(Math.Clamp(slot.Dirty, 0f, 1f), Math.Clamp(slot.Damage, 0f, 1f), Math.Clamp(slot.Dirt, 0f, 1f), (float)slot.Type),
        Extra = new Vector4(MathF.Max(slot.Glow, 0f), slot.BendIndex, 0f, 0f)
    };
}
