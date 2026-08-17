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

            ProcessGlyph(glyph, cursor, scale, color, vertices, indices);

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

        int pointOffset = 0;
        foreach (int contourEnd in glyph.EndPoints)
        {
            int pointCount = contourEnd - pointOffset + 1;
            if (pointCount < 3)
            {
                pointOffset = contourEnd + 1;
                continue;
            }

            var contourPoints = new ReadOnlySpan<GlyphPointF>(glyph.GlyphPoints, pointOffset, pointCount);

            // Accumulate interior points per-contour
            List<Vector2> solidPolygonPoints = new();
            ProcessContour(contourPoints, origin, scale, color, solidPolygonPoints, vertices, indices);

            // Triangulate each contour's interior independently
            TriangulateSolidInterior(solidPolygonPoints, color, vertices, indices);

            pointOffset = contourEnd + 1;
        }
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
        int len = points.Length;
        int i = 0;

        while (i < len)
        {
            var p0 = GetWorldPoint(points[i], origin, scale);

            bool p1Off = !points[(i + 1) % len].IsOnCurve();
            bool p2Off = !points[(i + 2) % len].IsOnCurve();

            if (p1Off && p2Off)
            {
                // 1. CUBIC BEZIER (OTF / CFF) - Two consecutive control points
                var p1 = GetWorldPoint(points[(i + 1) % len], origin, scale);
                var p2 = GetWorldPoint(points[(i + 2) % len], origin, scale);
                var p3 = GetWorldPoint(points[(i + 3) % len], origin, scale);

                AddCubicAsQuadraticCurves(p0, p1, p2, p3, color, solidPolygonPoints, vertices, indices);
                i += 3;
            }
            else if (p1Off)
            {
                // 2. QUADRATIC BEZIER (TTF) - Single control point
                var p1 = GetWorldPoint(points[(i + 1) % len], origin, scale);
                var p2 = GetWorldPoint(points[(i + 2) % len], origin, scale);

                AddCurveTriangle(p0, p1, p2, color, vertices, indices);

                solidPolygonPoints.Add(p0);
                solidPolygonPoints.Add(p2);
                i += 2;
            }
            else
            {
                // 3. STRAIGHT LINE SEGMENT
                solidPolygonPoints.Add(p0);
                i += 1;
            }
        }
    }

    private static void AddCubicAsQuadraticCurves(
        Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, Vector4 color,
        List<Vector2> solidPolygonPoints, List<TextCurveVertex> vertices, List<uint> indices)
    {
        // De Casteljau midpoint approximation to convert cubic segment to quadratic
        Vector2 q0 = p0;
        Vector2 q1 = 0.75f * p1 + 0.75f * p2 - 0.25f * p0 - 0.25f * p3;
        Vector2 q2 = p3;

        AddCurveTriangle(q0, q1, q2, color, vertices, indices);

        solidPolygonPoints.Add(q0);
        solidPolygonPoints.Add(q2);
    }

    private static void AddCurveTriangle(
        Vector2 p0, Vector2 p1, Vector2 p2, Vector4 color,
        List<TextCurveVertex> vertices, List<uint> indices)
    {
        uint baseIndex = (uint)vertices.Count;

        // Loop-Blinn UV space (u^2 - v = 0)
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

        Vector2 center = Vector2.Zero;
        foreach (var p in polygon) center += p;
        center /= polygon.Count;

        uint centerIdx = (uint)vertices.Count;
        // UV = (-1, -1) instructs shader to bypass curve math and fill solid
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

        // Close the contour fan
        indices.Add(centerIdx);
        indices.Add((uint)vertices.Count - 1);
        indices.Add(centerIdx + 1);
    }

    private static Vector2 GetWorldPoint(GlyphPointF p, Vector2 origin, float scale)
    {
        return new Vector2(origin.X + (p.X * scale), origin.Y + (p.Y * scale));
    }
} 