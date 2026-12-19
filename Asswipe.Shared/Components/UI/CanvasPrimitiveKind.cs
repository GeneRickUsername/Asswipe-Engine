using System.Numerics;

namespace Asswipe.Shared.Components.UI;

public enum CanvasPrimitiveKind : byte
{
    /// <summary>A screen-space segment from <see cref="CanvasPrimitive.A"/> to <see cref="CanvasPrimitive.B"/>, <see cref="CanvasPrimitive.Size"/> px thick.</summary>
    Line = 0,
    /// <summary>A round point at <see cref="CanvasPrimitive.A"/>, <see cref="CanvasPrimitive.Size"/> px across.</summary>
    Dot,
}

