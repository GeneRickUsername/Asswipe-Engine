using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct InstanceData
{
    public Matrix4x4 WorldMatrix;
    public uint BoneBufferOffset; // 0 for static meshes, or offset into bone palette SSBO

    /// <summary>Absolute index of this instance's first <see cref="GpuMaterialSlot"/> in the material slot SSBO.</summary>
    public uint MaterialSlotOffset;

    /// <summary>Number of material slots; 0 draws the mesh the old way (albedo texture times vertex colour).</summary>
    public uint MaterialSlotCount;

    private readonly float _padding2;
}
