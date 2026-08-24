using System.Numerics;
using Asswipe.Engine.Graphics.Buffers;
using OpenFontSharp;

namespace Asswipe.Engine.Graphics;

public class FontCurveMeshBuilder
{
    public static (List<TextCurveVertex> Vertices, List<uint> Indices) BuildTextMesh(
        Typeface typeface, string text, float fontSize, Vector4 color)
    {
        var vertices = new List<TextCurveVertex>();
        var indices = new List<uint>();

        float currentX = 0f;
        float currentY = 0f;
        float scale = typeface.CalculateScaleToPixelFromPointSize(fontSize);

        foreach (char c in text)
        {
            ushort glyphIndex = typeface.GetGlyphIndex(c);
            Glyph glyph = typeface.GetGlyph(glyphIndex);

            if (glyph == null) continue;

            // Extract glyph vector outlines
            var contours = glyph.GlyphPoints;

            // Loop through contours, converting line segments and quadratic curves 
            // to triangles:
            // - Solid interior triangles: UV = (-1, -1) -> Always filled
            // - Quadratic curve triangles: P0=(0,0), P1=(0.5,0), P2=(1,1)

            currentX += glyph.OriginalAdvanceWidth * scale;
        }

        return (vertices, indices);
    }
}