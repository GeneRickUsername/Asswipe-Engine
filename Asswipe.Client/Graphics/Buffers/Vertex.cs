using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Buffers;

[StructLayout(LayoutKind.Sequential)]
public struct Vertex
{
    public Vector3 Position;     // Location 0
    public Vector3 Normal;       // Location 1
    public Vector2 TexCoord;     // Location 2 (UV0: full mesh UVs, for effects)
    public Vector4 Color;        // Location 3
    public Vector4D<uint> BoneIndices; // Location 4 (uvec4 in GLSL)
    public Vector4 BoneWeights;  // Location 5 (vec4 in GLSL)

    /// <summary>
    /// Location 6. Per-triangle data, read <c>flat</c> in the shader so the triangle's first (provoking) vertex decides it.
    /// X = material slot (index into the instance's <c>MaterialComponent.Slots</c>), Y = extra per-triangle data
    /// (free for now; passed through to the fragment shader as <c>v_TriangleExtra</c>).
    /// </summary>
    public Vector2 UV1;

    /// <summary>Location 7. Detail UVs: where the material's tiling overlay texture is sampled (wood grain, leather, pores).</summary>
    public Vector2 UV2;

    /// <summary>UV channel 0: the mesh's full (unwrapped) UVs, used for effects (dirt and damage masks). Same field as <see cref="TexCoord"/>.</summary>
    public Vector2 UV0
    {
        readonly get => TexCoord;
        set => TexCoord = value;
    }

    /// <summary>Material slot stored in <see cref="UV1"/>.X.</summary>
    public int MaterialSlot
    {
        readonly get => (int)MathF.Round(UV1.X);
        set => UV1.X = value;
    }

    /// <summary>
    /// Alias for TexCoord to support mesh loaders and generators expecting UV.
    /// </summary>
    public Vector2 UV
    {
        readonly get => TexCoord;
        set => TexCoord = value;
    }

    public static VertexInputBindingDescription GetBindingDescription()
    {
        return new VertexInputBindingDescription
        {
            Binding = 0,
            Stride = (uint)Unsafe.SizeOf<Vertex>(),
            InputRate = VertexInputRate.Vertex
        };
    }

    public static VertexInputAttributeDescription[] GetAttributeDescriptions()
    {
        return new VertexInputAttributeDescription[]
        {
            // Position (location = 0)
            new VertexInputAttributeDescription
            {
                Binding = 0,
                Location = 0,
                Format = Format.R32G32B32Sfloat,
                Offset = (uint)Marshal.OffsetOf<Vertex>(nameof(Position))
            },
            // Normal (location = 1)
            new VertexInputAttributeDescription
            {
                Binding = 0,
                Location = 1,
                Format = Format.R32G32B32Sfloat,
                Offset = (uint)Marshal.OffsetOf<Vertex>(nameof(Normal))
            },
            // TexCoord / UV (location = 2)
            new VertexInputAttributeDescription
            {
                Binding = 0,
                Location = 2,
                Format = Format.R32G32Sfloat,
                Offset = (uint)Marshal.OffsetOf<Vertex>(nameof(TexCoord))
            },
            // Color (location = 3)
            new VertexInputAttributeDescription
            {
                Binding = 0,
                Location = 3,
                Format = Format.R32G32B32A32Sfloat,
                Offset = (uint)Marshal.OffsetOf<Vertex>(nameof(Color))
            },
            // BoneIndices (location = 4 - matches GLSL uvec4)
            new VertexInputAttributeDescription
            {
                Binding = 0,
                Location = 4,
                Format = Format.R32G32B32A32Uint,
                Offset = (uint)Marshal.OffsetOf<Vertex>(nameof(BoneIndices))
            },
            // BoneWeights (location = 5 - matches GLSL vec4)
            new VertexInputAttributeDescription
            {
                Binding = 0,
                Location = 5,
                Format = Format.R32G32B32A32Sfloat,
                Offset = (uint)Marshal.OffsetOf<Vertex>(nameof(BoneWeights))
            },
            // UV1 (location = 6): x = material slot, y = extra per-triangle data
            new VertexInputAttributeDescription
            {
                Binding = 0,
                Location = 6,
                Format = Format.R32G32Sfloat,
                Offset = (uint)Marshal.OffsetOf<Vertex>(nameof(UV1))
            },
            // UV2 (location = 7): detail / overlay UVs
            new VertexInputAttributeDescription
            {
                Binding = 0,
                Location = 7,
                Format = Format.R32G32Sfloat,
                Offset = (uint)Marshal.OffsetOf<Vertex>(nameof(UV2))
            }
        };
    }
}
