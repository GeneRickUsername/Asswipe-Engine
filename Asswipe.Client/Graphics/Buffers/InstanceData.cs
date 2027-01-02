using System.Numerics;
using System.Runtime.InteropServices;

namespace Asswipe.Client.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct InstanceData
{
    /// <summary>With world axes, from the origin of its scene (SceneGeometrySystem).</summary>
    public Matrix4x4 WorldMatrix;
    public uint BoneBufferOffset; // 0 for static meshes, or offset into bone palette SSBO

    /// <summary>Absolute index of this instance's first <see cref="GpuMaterialSlot"/> in the material slot SSBO.</summary>
    public uint MaterialSlotOffset;

    /// <summary>Number of material slots; 0 draws the mesh the old way (albedo texture times vertex colour).</summary>
    public uint MaterialSlotCount;

    /// <summary>
    /// Layer of this instance's per-body damage texture (R damage, G dirt, B water, A blood) in the
    /// <c>BodyDamageTextures</c> array, sampled on UV0. 0 = none (layer 0 is kept blank).
    /// </summary>
    public uint DamageLayer;

    /// <summary>How brightly it shines in its own colour (<see cref="Asswipe.Shared.Components.Graphics.GlowComponent"/>).</summary>
    public float Glow;

    /// <summary>World-space cloth wind vector XZ (m/s) and signed cloth clock (+time = soft cloth, -time = heavy mail, 0 = rigid).</summary>
    public float ClothWindX;
    public float ClothWindZ;
    public float ClothTime;

    /// <summary>Absolute index into GlobalBoneSsbo holding 4 Matrix4x4s of selective 4x4 XPBD proxy cloth displacements (0 = wind-only).</summary>
    public uint ClothSimOffset;
    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
}
