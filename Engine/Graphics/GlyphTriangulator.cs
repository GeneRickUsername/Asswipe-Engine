using System.Numerics;
using OpenFontSharp;

namespace Asswipe.Engine.Graphics;

public static class GlyphTriangulator
{
    public static (List<TextCurveVertex> Vertices, List<uint> Indices) BuildTextMesh(
        Typeface typeface, string text, float fontSize, Vector4 color)
    {
        var vertices = new List<TextCurveVertex>();
        var indices = new List<uint>();

        float scale = typeface.CalculateScaleToPixelFromPointSize(fontSize);
        Vector2 cursor = Vector2.Zero;

        foreach (char c in text)
        {
            ushort glyphIndex = typeface.GetGlyphIndex(c);
            Glyph glyph = typeface.GetGlyph(glyphIndex);

            if (glyph == null) continue;

            // Generate geometry for this specific glyph at the current cursor offset
            ProcessGlyph(glyph, cursor, scale, color, vertices, indices);

            // Advance cursor for the next character
            cursor.X += glyph.OriginalAdvanceWidth * scale;
        }

        return (vertices, indices);
    }

    private static void ProcessGlyph(
        Glyph glyph,
        Vector2 origin,
        float scale,
        Vector4 color,
        List<TextCurveVertex> vertices,
        List<uint> indices)
    {
        if (glyph.GlyphPoints == null || glyph.GlyphPoints.Length == 0) return;

        // 1. Deconstruct Glyph contours into Lines and Quadratic Béziers
        List<Vector2> solidPolygonPoints = new();

        int pointOffset = 0;
        foreach (int contourEnd in glyph.EndPoints)
        {
            int pointCount = contourEnd - pointOffset + 1;
            var contourPoints = new ReadOnlySpan<GlyphPointF>(glyph.GlyphPoints, pointOffset, pointCount);

            ProcessContour(contourPoints, origin, scale, color, solidPolygonPoints, vertices, indices);

            pointOffset = contourEnd + 1;
        }

        // 2. Triangulate Solid Interior using Ear-Clipping / Fan Triangulation
        TriangulateSolidInterior(solidPolygonPoints, color, vertices, indices);
    }

    private static void ProcessContour(
        ReadOnlySpan<GlyphPointF> points,
        Vector2 origin,
        float scale,
        Vector4 color,
        List<Vector2> solidPolygonPoints,
        List<TextCurveVertex> vertices,
        List<uint> indices)
    {
        if (points.Length < 3) return;

        int i = 0;
        while (i < points.Length)
        {
            var p0 = GetWorldPoint(points[i], origin, scale);
            var p1 = GetWorldPoint(points[(i + 1) % points.Length], origin, scale);

            if (!points[(i + 1) % points.Length].IsOnCurve())
            {
                // Quadratic Bézier Curve (p0 -> control p1 -> p2)
                var p2 = GetWorldPoint(points[(i + 2) % points.Length], origin, scale);

                // Add curve triangle for GPU evaluation
                AddCurveTriangle(p0, p1, p2, color, vertices, indices);

                // For solid filling, approximate the curve edge
                solidPolygonPoints.Add(p0);
                solidPolygonPoints.Add(p2);

                i += 2; // Advanced past control point and end point
            }
            else
            {
                // Straight Line Segment
                solidPolygonPoints.Add(p0);
                i += 1;
            }
        }
    }
    private static void AddCubicAsQuadraticCurves(
    Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, Vector4 color,
    List<Vector2> solidPolygonPoints, List<TextCurveVertex> vertices, List<uint> indices)
    {
        // Midpoint evaluation (de Casteljau's algorithm at t = 0.5)
        Vector2 q0 = p0;
        Vector2 q1 = 0.75f * p1 + 0.75f * p2 - 0.25f * p0 - 0.25f * p3; // Approx quad control point
        Vector2 q2 = p3;

        // Add converted quadratic curve triangle for Loop-Blinn shader
        AddCurveTriangle(q0, q1, q2, color, vertices, indices);

        solidPolygonPoints.Add(q0);
        solidPolygonPoints.Add(q2);
    }

    private static void AddCurveTriangle(
        Vector2 p0, Vector2 p1, Vector2 p2, Vector4 color,
        List<TextCurveVertex> vertices, List<uint> indices)
    {
        uint baseIndex = (uint)vertices.Count;

        // Loop-Blinn UV coordinates:
        // P0 = (0, 0)
        // P1 = (0.5, 0)
        // P2 = (1, 1)
        vertices.Add(new TextCurveVertex { Position = p0, UV = new Vector2(0.0f, 0.0f), Color = color });
        vertices.Add(new TextCurveVertex { Position = p1, UV = new Vector2(0.5f, 0.0f), Color = color });
        vertices.Add(new TextCurveVertex { Position = p2, UV = new Vector2(1.0f, 1.0f), Color = color });

        indices.Add(baseIndex);
        indices.Add(baseIndex + 1);
        indices.Add(baseIndex + 2);
    }

    private static void TriangulateSolidInterior(
        List<Vector2> polygon, Vector4 color,
        List<TextCurveVertex> vertices, List<uint> indices)
    {
        if (polygon.Count < 3) return;

        // Simple Center-Fan Triangulation for Glyph Interior
        // Note: For complex multi-contour glyphs (like 'O' or 'B' with holes), 
        // use an Ear-Clipping or LibTessDotNet tessellation pass here.

        Vector2 center = Vector2.Zero;
        foreach (var p in polygon) center += p;
        center /= polygon.Count;

        uint centerIdx = (uint)vertices.Count;
        // UV = (-1, -1) tells the shader to skip curve math and draw solid color
        vertices.Add(new TextCurveVertex { Position = center, UV = new Vector2(-1.0f, -1.0f), Color = color });

        for (int i = 0; i < polygon.Count; i++)
        {
            uint currentIdx = (uint)vertices.Count;
            vertices.Add(new TextCurveVertex { Position = polygon[i], UV = new Vector2(-1.0f, -1.0f), Color = color });

            if (i > 0)
            {
                indices.Add(centerIdx);
                indices.Add(currentIdx - 1);
                indices.Add(currentIdx);
            }
        }

        // Close the loop
        indices.Add(centerIdx);
        indices.Add((uint)vertices.Count - 1);
        indices.Add(centerIdx + 1);
    }

    private static Vector2 GetWorldPoint(GlyphPointF p, Vector2 origin, float scale)
    {
        return new Vector2(origin.X + (p.X * scale), origin.Y + (p.Y * scale));
    }
}