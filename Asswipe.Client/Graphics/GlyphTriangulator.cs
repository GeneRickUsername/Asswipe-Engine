using System.Numerics;

using Asswipe.Shared.Graphics.Buffers;
using OpenFontSharp;

namespace Asswipe.Client.Graphics;

public static class GlyphTriangulator
{
    private static readonly Vector3 DefaultNormal = new Vector3(0.0f, 0.0f, 1.0f);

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

            float advance = GetGlyphAdvance(glyph, typeface, scale);
            cursor.X += advance;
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

            var contourPoints = glyph.GlyphPoints.AsSpan(pointOffset, pointCount);

            List<Vector2> solidPolygonPoints = new();
            ProcessContour(contourPoints, origin, scale, color, solidPolygonPoints, vertices, indices);

            // Ear-clipping triangulation for interior mesh (handles concave geometry)
            TriangulateEarClipping(solidPolygonPoints, color, vertices, indices);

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
        if (len < 3) return;

        // Unroll TrueType contours resolving implicit midpoint on-curve points
        List<(Vector2 Pos, bool IsOnCurve)> decompressed = new();

        for (int i = 0; i < len; i++)
        {
            var curr = points[i];
            var next = points[(i + 1) % len];

            Vector2 currWorld = GetWorldPoint(curr, origin, scale);
            bool currOn = curr.IsOnCurve();
            bool nextOn = next.IsOnCurve();

            decompressed.Add((currWorld, currOn));

            // If two off-curve points are adjacent, add implicit midpoint
            if (!currOn && !nextOn)
            {
                Vector2 nextWorld = GetWorldPoint(next, origin, scale);
                Vector2 midWorld = (currWorld + nextWorld) * 0.5f;
                decompressed.Add((midWorld, true)); // Implied on-curve point
            }
        }

        int count = decompressed.Count;
        for (int i = 0; i < count; i++)
        {
            var p0 = decompressed[i];
            var p1 = decompressed[(i + 1) % count];

            if (p0.IsOnCurve && !p1.IsOnCurve)
            {
                var p2 = decompressed[(i + 2) % count];

                // Quadratic Bezier curve triangle
                AddCurveTriangle(p0.Pos, p1.Pos, p2.Pos, color, vertices, indices);

                solidPolygonPoints.Add(p0.Pos);
                solidPolygonPoints.Add(p2.Pos);
                i++; // Skip control point
            }
            else if (p0.IsOnCurve && p1.IsOnCurve)
            {
                // Straight edge segment
                solidPolygonPoints.Add(p0.Pos);
            }
        }
    }

    private static void AddCurveTriangle(
        Vector2 p0, Vector2 p1, Vector2 p2, Vector4 color,
        List<TextCurveVertex> vertices, List<uint> indices)
    {
        uint baseIndex = (uint)vertices.Count;

        vertices.Add(new TextCurveVertex { Position = new Vector3(p0, 0.0f), Normal = DefaultNormal, UV = new Vector2(0.0f, 0.0f), Color = color });
        vertices.Add(new TextCurveVertex { Position = new Vector3(p1, 0.0f), Normal = DefaultNormal, UV = new Vector2(0.5f, 0.0f), Color = color });
        vertices.Add(new TextCurveVertex { Position = new Vector3(p2, 0.0f), Normal = DefaultNormal, UV = new Vector2(1.0f, 1.0f), Color = color });

        indices.Add(baseIndex);
        indices.Add(baseIndex + 1);
        indices.Add(baseIndex + 2);
    }

    private static void TriangulateEarClipping(
    List<Vector2> polygon, Vector4 color,
    List<TextCurveVertex> vertices, List<uint> indices)
    {
        if (polygon.Count < 3) return;

        List<Vector2> poly = new(polygon.Capacity);
        for (int i = 0; i < polygon.Count; i++)
        {
            if (poly.Count == 0 || Vector2.DistanceSquared(polygon[i], poly[^1]) > 0.00001f)
            {
                poly.Add(polygon[i]);
            }
        }

        if (poly.Count < 3) return;

        // Calculate signed area to determine contour winding direction
        float area = 0.0f;
        for (int i = 0; i < poly.Count; i++)
        {
            Vector2 curr = poly[i];
            Vector2 next = poly[(i + 1) % poly.Count];
            area += (next.X - curr.X) * (next.Y + curr.Y);
        }
        bool isClockwise = area > 0.0f;

        List<int> V = new();
        for (int i = 0; i < poly.Count; i++) V.Add(i);

        int count = poly.Count;
        int timeout = count * 2;

        while (count > 2 && timeout > 0)
        {
            timeout--;
            bool earFound = false;

            for (int i = 0; i < count; i++)
            {
                int prev = V[(i + count - 1) % count];
                int curr = V[i];
                int next = V[(i + 1) % count];

                Vector2 a = poly[prev];
                Vector2 b = poly[curr];
                Vector2 c = poly[next];

                if (IsEar(a, b, c, poly, V, count, isClockwise))
                {
                    uint baseIdx = (uint)vertices.Count;

                    vertices.Add(new TextCurveVertex { Position = new Vector3(a, 0.0f), Normal = DefaultNormal, UV = new Vector2(-1.0f, -1.0f), Color = color });
                    vertices.Add(new TextCurveVertex { Position = new Vector3(b, 0.0f), Normal = DefaultNormal, UV = new Vector2(-1.0f, -1.0f), Color = color });
                    vertices.Add(new TextCurveVertex { Position = new Vector3(c, 0.0f), Normal = DefaultNormal, UV = new Vector2(-1.0f, -1.0f), Color = color });

                    indices.Add(baseIdx);
                    indices.Add(baseIdx + 1);
                    indices.Add(baseIdx + 2);

                    V.RemoveAt(i);
                    count--;
                    earFound = true;
                    break;
                }
            }

            if (!earFound) break;
        }
    }

    private static bool IsEar(Vector2 a, Vector2 b, Vector2 c, List<Vector2> poly, List<int> V, int count, bool isClockwise)
    {
        float cross = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

        // Adjust convex test based on winding orientation
        if (isClockwise ? (cross >= -0.000001f) : (cross <= 0.000001f))
            return false;

        for (int i = 0; i < count; i++)
        {
            Vector2 p = poly[V[i]];
            if (p == a || p == b || p == c) continue;
            if (PointInTriangle(p, a, b, c)) return false;
        }

        return true;
    }

    private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float det = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
        if (MathF.Abs(det) < 0.000001f) return false;

        float alpha = ((b.Y - c.Y) * (p.X - c.X) + (c.X - b.X) * (p.Y - c.Y)) / det;
        float beta = ((c.Y - a.Y) * (p.X - c.X) + (a.X - c.X) * (p.Y - c.Y)) / det;
        float gamma = 1.0f - alpha - beta;

        return alpha >= 0 && beta >= 0 && gamma >= 0;
    }

    private static Vector2 GetWorldPoint(GlyphPointF p, Vector2 origin, float scale)
    {
        // +Y stays pointing Up to match standard 3D world space
        return new Vector2(origin.X + (p.X * scale), origin.Y + (p.Y * scale));
    }

    private static float GetGlyphAdvance(Glyph glyph, Typeface typeface, float scale)
    {
        // 1. Try standard advance properties
        if (glyph.OriginalAdvanceWidth > 0)
            return glyph.OriginalAdvanceWidth * scale;

        // 2. Try glyph bounds (XMax - XMin + LeftSideBearing)
        float glyphWidth = glyph.Bounds.XMax - glyph.Bounds.XMin;
        if (glyphWidth > 0)
        {
            // Add ~15% padding for character spacing if bearing isn't exposed
            return (glyphWidth + (typeface.UnitsPerEm * 0.1f)) * scale;
        }

        // 3. Absolute fallback for whitespace / missing glyph bounds (e.g. ' ')
        return typeface.UnitsPerEm * 0.33f * scale;
    }
}
