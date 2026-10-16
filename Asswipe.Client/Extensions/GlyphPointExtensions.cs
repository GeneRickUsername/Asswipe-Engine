using System.Runtime.CompilerServices;

using OpenFontSharp;

public static class GlyphPointExtensions
{
    // Generates a zero-overhead accessor for the internal 'onCurve' field
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "onCurve")]
    public static extern ref bool GetOnCurve(ref readonly GlyphPointF point);

    public static bool IsOnCurve(this in GlyphPointF point)
    {
        return GetOnCurve(in point);
    }
}
