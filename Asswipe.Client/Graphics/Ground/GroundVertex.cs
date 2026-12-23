using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Ground;

/// <summary>A point of the drawn ground (<c>vertexLayout: Ground</c>).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct GroundVertex
{
    /// <summary>From the middle of its patch.</summary>
    public Vector3 Position;
    public Vector3 Normal;
    /// <summary>Height as a share of the planet's height range, rain and warmth.</summary>
    public Vector3 Climate;

    public static VertexInputBindingDescription GetBindingDescription() => new() { Binding = 0, Stride = (uint)Marshal.SizeOf<GroundVertex>(), InputRate = VertexInputRate.Vertex };

    public static VertexInputAttributeDescription[] GetAttributeDescriptions() =>
    [
        new() { Location = 0, Format = Format.R32G32B32Sfloat, Offset = 0 },
        new() { Location = 1, Format = Format.R32G32B32Sfloat, Offset = 12 },
        new() { Location = 2, Format = Format.R32G32B32Sfloat, Offset = 24 }
    ];
}
