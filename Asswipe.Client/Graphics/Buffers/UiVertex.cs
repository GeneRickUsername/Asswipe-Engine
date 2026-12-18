using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Asswipe.Client.Graphics.Buffers;

/// <summary>
/// Screen-space widget vertex. One quad (4 vertices) per panel or glyph.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct UiVertex
{
    public Vector2 Position;     // Location 0: framebuffer pixels, origin top-left
    public Vector2 TexCoord;     // Location 1
    public Vector4 Color;        // Location 2: linear RGBA
    public Vector4 BorderColor;  // Location 3: linear RGBA
    public Vector4 Shape;        // Location 4: xy = pixel offset from rect centre, zw = rect half-size
    public Vector4 Params;       // Location 5: x = corner radius, y = border thickness, z = mode (0 shape, 1 textured/glyph)
    public Vector4 Clip;         // Location 6: pixel clip rect (x0, y0, x1, y1); fragments outside are discarded

    public const float ModeShape = 0f;
    public const float ModeTextured = 1f;

    public static VertexInputBindingDescription GetBindingDescription()
    {
        return new VertexInputBindingDescription
        {
            Binding = 0,
            Stride = (uint)Unsafe.SizeOf<UiVertex>(),
            InputRate = VertexInputRate.Vertex
        };
    }

    public static VertexInputAttributeDescription[] GetAttributeDescriptions()
    {
        return new VertexInputAttributeDescription[]
        {
            new() { Binding = 0, Location = 0, Format = Format.R32G32Sfloat, Offset = (uint)Marshal.OffsetOf<UiVertex>(nameof(Position)) },
            new() { Binding = 0, Location = 1, Format = Format.R32G32Sfloat, Offset = (uint)Marshal.OffsetOf<UiVertex>(nameof(TexCoord)) },
            new() { Binding = 0, Location = 2, Format = Format.R32G32B32A32Sfloat, Offset = (uint)Marshal.OffsetOf<UiVertex>(nameof(Color)) },
            new() { Binding = 0, Location = 3, Format = Format.R32G32B32A32Sfloat, Offset = (uint)Marshal.OffsetOf<UiVertex>(nameof(BorderColor)) },
            new() { Binding = 0, Location = 4, Format = Format.R32G32B32A32Sfloat, Offset = (uint)Marshal.OffsetOf<UiVertex>(nameof(Shape)) },
            new() { Binding = 0, Location = 5, Format = Format.R32G32B32A32Sfloat, Offset = (uint)Marshal.OffsetOf<UiVertex>(nameof(Params)) },
            new() { Binding = 0, Location = 6, Format = Format.R32G32B32A32Sfloat, Offset = (uint)Marshal.OffsetOf<UiVertex>(nameof(Clip)) },
        };
    }
}
