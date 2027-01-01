using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using static Asswipe.Client.Graphics.TrimSheetGenerator;

namespace Asswipe.Client.Graphics;

/// <summary>Archetype identifiers for modular settlement buildings and street props (all UV-mapped to X-seamless trim sheets).</summary>
public enum BuildingArchetype : byte
{
    CottageSmall = 0,
    CottageLong = 1,
    TownhouseNarrow = 2,
    ShopCorner = 3,
    Warehouse = 4,
    CityMidrise = 5,
    StreetLamp = 6,
    MarketStall = 7,
    StoneWell = 8
}

/// <summary>Road surface material strip selector on <see cref="TrimSheetKind.Road"/>.</summary>
public enum RoadSurfaceKind : byte
{
    Dirt = 0,
    Cobble = 1,
    Asphalt = 2
}

/// <summary>
/// Builds modular architectural building meshes, street-dressing props, and terrain-conforming spherical road ribbons,
/// all cleanly UV-unwrapped onto <see cref="TrimSheetGenerator"/>'s X-axis seamless strips at consistent 4 m/tile texel density.
/// Every building includes a deep rusticated stone foundation skirt (<c>y = -3.0..0.0 m</c>) so buildings sit solidly on
/// sloped hills and curved planets with zero floating corners.
/// </summary>
public static class SettlementMeshBuilder
{
    /// <summary>Meters per 1.0 U-tile along the seamless X axis of the trim sheet.</summary>
    public const float TileMeters = 4.0f;
    private static readonly Vector4 White = Vector4.One;

    private sealed class MeshAcc
    {
        public readonly List<Vertex> Verts = new(512);
        public readonly List<uint> Indices = new(1024);

        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float u0, float u1, Strip strip, Vector4? tint = null, bool flipV = false)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            float len = n.Length();
            if (len < 1e-6f) return;
            n /= len;
            uint s = (uint)Verts.Count;
            float va = flipV ? strip.V0 : strip.V1;
            float vb = flipV ? strip.V1 : strip.V0;
            var col = tint ?? White;
            Verts.Add(new Vertex { Position = a, Normal = n, UV = new(u0, va), Color = col });
            Verts.Add(new Vertex { Position = b, Normal = n, UV = new(u1, va), Color = col });
            Verts.Add(new Vertex { Position = c, Normal = n, UV = new(u1, vb), Color = col });
            Verts.Add(new Vertex { Position = d, Normal = n, UV = new(u0, vb), Color = col });
            Indices.Add(s); Indices.Add(s + 1); Indices.Add(s + 2);
            Indices.Add(s); Indices.Add(s + 2); Indices.Add(s + 3);
        }

        public void Tri(Vector3 a, Vector3 b, Vector3 c, Vector2 uva, Vector2 uvb, Vector2 uvc, Vector4? tint = null)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            float len = n.Length();
            if (len < 1e-6f) return;
            n /= len;
            uint s = (uint)Verts.Count;
            var col = tint ?? White;
            Verts.Add(new Vertex { Position = a, Normal = n, UV = uva, Color = col });
            Verts.Add(new Vertex { Position = b, Normal = n, UV = uvb, Color = col });
            Verts.Add(new Vertex { Position = c, Normal = n, UV = uvc, Color = col });
            Indices.Add(s); Indices.Add(s + 1); Indices.Add(s + 2);
        }

        /// <summary>Axis-aligned solid box with horizontal X-seamless strip wrapped around all 4 sides and optional top/bottom.</summary>
        public void Box(float cx, float y0, float cz, float w, float h, float d, Strip sideStrip, Strip? topStrip = null, Vector4? tint = null, bool bottom = false)
        {
            float x0 = cx - w * 0.5f, x1 = cx + w * 0.5f;
            float z0 = cz - d * 0.5f, z1 = cz + d * 0.5f;
            float y1 = y0 + h;
            float uw = w / TileMeters, ud = d / TileMeters;
            // +Z front, +X right, -Z back, -X left (counter-clockwise outward!)
            Quad(new(x0, y0, z1), new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1), 0f, uw, sideStrip, tint);
            Quad(new(x1, y0, z1), new(x1, y0, z0), new(x1, y1, z0), new(x1, y1, z1), uw, uw + ud, sideStrip, tint);
            Quad(new(x1, y0, z0), new(x0, y0, z0), new(x0, y1, z0), new(x1, y1, z0), uw + ud, uw * 2f + ud, sideStrip, tint);
            Quad(new(x0, y0, z0), new(x0, y0, z1), new(x0, y1, z1), new(x0, y1, z0), uw * 2f + ud, (uw + ud) * 2f, sideStrip, tint);
            if (topStrip is { } ts)
                Quad(new(x0, y1, z1), new(x1, y1, z1), new(x1, y1, z0), new(x0, y1, z0), 0f, uw, ts, tint);
            if (bottom)
                Quad(new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1), 0f, uw, sideStrip, tint);
        }

        /// <summary>One story facade band: wall bottom/top + rhythmic windows on all 4 sides, plus ground-floor door on +Z front.</summary>
        public void Story(float w, float d, float y0, float h, bool groundFloor, bool storefront, Vector4? tint = null)
        {
            float x0 = -w * 0.5f, x1 = w * 0.5f;
            float z0 = -d * 0.5f, z1 = d * 0.5f;
            float uw = w / TileMeters, ud = d / TileMeters;

            if (groundFloor)
            {
                // Front wall (+Z): split into Door/Storefront lower band + upper lintel/wall band
                float doorTop = y0 + MathF.Min(h * 0.78f, 2.35f);
                if (storefront)
                {
                    // Full storefront bay across front + angled cloth awning overhanging +Z!
                    Quad(new(x0, y0, z1), new(x1, y0, z1), new(x1, doorTop, z1), new(x0, doorTop, z1), 0f, MathF.Max(1f, MathF.Round(w / 2.2f) * 0.5f), Door, tint);
                    Quad(new(x0, doorTop, z1), new(x1, doorTop, z1), new(x1, y0 + h, z1), new(x0, y0 + h, z1), 0f, uw, Wall, tint);
                    // Projecting striped cloth awning (+Z)
                    float awnZ = z1 + 1.15f;
                    float awnBot = doorTop - 0.35f;
                    Quad(new(x0 - 0.1f, awnBot, awnZ), new(x1 + 0.1f, awnBot, awnZ), new(x1 + 0.1f, doorTop + 0.15f, z1), new(x0 - 0.1f, doorTop + 0.15f, z1), 0.25f, 0.25f + MathF.Max(0.5f, w / 3.5f), Door, tint);
                    Quad(new(x0 - 0.1f, awnBot - 0.18f, awnZ), new(x1 + 0.1f, awnBot - 0.18f, awnZ), new(x1 + 0.1f, awnBot, awnZ), new(x0 - 0.1f, awnBot, awnZ), 0.25f, 0.25f + MathF.Max(0.5f, w / 3.5f), Door, tint);
                }
                else
                {
                    // Center door bay (2.0 m wide) flanked by wall/window bays
                    float doorHalf = MathF.Min(1.05f, w * 0.22f);
                    // Left & right of door
                    if (x1 - doorHalf > 0.2f)
                    {
                        float sideW = (w * 0.5f) - doorHalf;
                        float sideU = sideW / TileMeters;
                        // Lower wall + window band on left & right of door
                        Quad(new(x0, y0, z1), new(-doorHalf, y0, z1), new(-doorHalf, y0 + 0.85f, z1), new(x0, y0 + 0.85f, z1), 0f, sideU, Wall, tint);
                        Quad(new(x0, y0 + 0.85f, z1), new(-doorHalf, y0 + 0.85f, z1), new(-doorHalf, doorTop, z1), new(x0, doorTop, z1), 0f, MathF.Max(0.25f, MathF.Round(sideW / 1.8f) * 0.25f), Window, tint);
                        Quad(new(doorHalf, y0, z1), new(x1, y0, z1), new(x1, y0 + 0.85f, z1), new(doorHalf, y0 + 0.85f, z1), 0f, sideU, Wall, tint);
                        Quad(new(doorHalf, y0 + 0.85f, z1), new(x1, y0 + 0.85f, z1), new(x1, doorTop, z1), new(doorHalf, doorTop, z1), 0.25f, 0.25f + MathF.Max(0.25f, MathF.Round(sideW / 1.8f) * 0.25f), Window, tint);
                    }
                    // Center door bay (U 0..0.25 = door bay 0 on strip!)
                    Quad(new(-doorHalf, y0, z1), new(doorHalf, y0, z1), new(doorHalf, doorTop, z1), new(-doorHalf, doorTop, z1), 0.0f, 0.25f, Door, tint);
                    // Upper fascia above door
                    Quad(new(x0, doorTop, z1), new(x1, doorTop, z1), new(x1, y0 + h, z1), new(x0, y0 + h, z1), 0f, uw, Wall, tint);
                    // Small stone step in front of doorway
                    Box(0f, y0 - 0.22f, z1 + 0.32f, doorHalf * 2.1f, 0.26f, 0.65f, Foundation, Foundation, tint);
                }

                // Other 3 walls: lower wall + window strip + upper wall
                SideWithWindows(new(x1, y0, z1), new(x1, y0, z0), d, h, tint);
                SideWithWindows(new(x1, y0, z0), new(x0, y0, z0), w, h, tint);
                SideWithWindows(new(x0, y0, z0), new(x0, y0, z1), d, h, tint);
            }
            else
            {
                SideWithWindows(new(x0, y0, z1), new(x1, y0, z1), w, h, tint);
                SideWithWindows(new(x1, y0, z1), new(x1, y0, z0), d, h, tint);
                SideWithWindows(new(x1, y0, z0), new(x0, y0, z0), w, h, tint);
                SideWithWindows(new(x0, y0, z0), new(x0, y0, z1), d, h, tint);
            }
        }

        private void SideWithWindows(Vector3 p0, Vector3 p1, float length, float h, Vector4? tint)
        {
            float uw = length / TileMeters;
            float wBot = h * 0.26f;
            float wTop = h * 0.80f;
            float winU = MathF.Max(0.25f, MathF.Round(length / 2.2f) * 0.25f);
            Vector3 up = Vector3.UnitY;
            Quad(p0, p1, p1 + up * wBot, p0 + up * wBot, 0f, uw, Wall, tint);
            Quad(p0 + up * wBot, p1 + up * wBot, p1 + up * wTop, p0 + up * wTop, 0f, winU, Window, tint);
            Quad(p0 + up * wTop, p1 + up * wTop, p1 + up * h, p0 + up * h, 0f, uw, Wall, tint);
        }

        /// <summary>Pitched gable roof running along X (ridge parallel to street) with overhangs + gable triangles + ridge cap.</summary>
        public void GableRoof(float w, float d, float yBase, float ridgeH, float overhang, Vector4? tint = null)
        {
            float hw = w * 0.5f + overhang;
            float hd = d * 0.5f + overhang;
            float yPeak = yBase + ridgeH;
            float slopeLen = MathF.Sqrt(hd * hd + ridgeH * ridgeH);
            float uLen = (hw * 2f) / TileMeters;
            // Front (+Z) & back (-Z) roof slopes (seamless tiles along X!)
            Quad(new(-hw, yBase, hd), new(hw, yBase, hd), new(hw, yPeak, 0f), new(-hw, yPeak, 0f), 0f, uLen, Roof, tint);
            Quad(new(hw, yBase, -hd), new(-hw, yBase, -hd), new(-hw, yPeak, 0f), new(hw, yPeak, 0f), 0f, uLen, Roof, tint);
            // Underside soffit edges so roof never looks paper-thin from below
            Quad(new(hw, yBase, hd), new(-hw, yBase, hd), new(-hw, yBase, d * 0.5f), new(hw, yBase, d * 0.5f), 0f, uLen, Cornice, tint);
            Quad(new(-hw, yBase, -hd), new(hw, yBase, -hd), new(hw, yBase, -d * 0.5f), new(-hw, yBase, -d * 0.5f), 0f, uLen, Cornice, tint);
            // Left (-X) & right (+X) gable end triangles (flush with walls)
            float gW = w * 0.5f, gD = d * 0.5f;
            Tri(new(gW, yBase, gD), new(gW, yBase, -gD), new(gW, yPeak, 0f),
                new(0f, Wall.V1), new(d / TileMeters, Wall.V1), new(d * 0.5f / TileMeters, Wall.V0), tint);
            Tri(new(-gW, yBase, -gD), new(-gW, yBase, gD), new(-gW, yPeak, 0f),
                new(0f, Wall.V1), new(d / TileMeters, Wall.V1), new(d * 0.5f / TileMeters, Wall.V0), tint);
            // Dark metal/tile ridge beam along peak
            Box(0f, yPeak - 0.08f, 0f, hw * 2.02f, 0.22f, 0.28f, Accent, Accent, tint);
        }

        /// <summary>4-sided hipped roof for corner shops and civic buildings.</summary>
        public void HipRoof(float w, float d, float yBase, float ridgeH, float overhang, Vector4? tint = null)
        {
            float hw = w * 0.5f + overhang;
            float hd = d * 0.5f + overhang;
            float rw = MathF.Max(0.4f, hw - hd * 0.55f);
            float yPeak = yBase + ridgeH;
            float uW = (hw * 2f) / TileMeters, uD = (hd * 2f) / TileMeters;
            // Front (+Z) & Back (-Z) trapezoids
            Quad(new(-hw, yBase, hd), new(hw, yBase, hd), new(rw, yPeak, 0f), new(-rw, yPeak, 0f), 0f, uW, Roof, tint);
            Quad(new(hw, yBase, -hd), new(-hw, yBase, -hd), new(-rw, yPeak, 0f), new(rw, yPeak, 0f), 0f, uW, Roof, tint);
            // Right (+X) & Left (-X) triangles
            Tri(new(hw, yBase, hd), new(hw, yBase, -hd), new(rw, yPeak, 0f),
                new(0f, Roof.V1), new(uD, Roof.V1), new(uD * 0.5f, Roof.V0), tint);
            Tri(new(-hw, yBase, -hd), new(-hw, yBase, hd), new(-rw, yPeak, 0f),
                new(0f, Roof.V1), new(uD, Roof.V1), new(uD * 0.5f, Roof.V0), tint);
            Box(0f, yPeak - 0.06f, 0f, rw * 2.05f, 0.20f, 0.26f, Accent, Accent, tint);
        }
    }

    /// <summary>Builds a complete modular architectural building or street prop mesh UV-mapped to the X-seamless trim sheets.</summary>
    public static (Vertex[] Vertices, uint[] Indices, Vector3 ColliderSize, Vector3 ColliderCenter) BuildBuilding(BuildingArchetype archetype)
    {
        var acc = new MeshAcc();
        Vector3 colSize, colCenter;

        switch (archetype)
        {
            case BuildingArchetype.CottageSmall:
            {
                float w = 6.0f, d = 5.0f;
                // Deep stone foundation plinth (-3.0..0.6 m) so zero floating on planet slopes!
                acc.Box(0f, -3.0f, 0f, w + 0.25f, 3.6f, d + 0.25f, Foundation, Foundation);
                acc.Story(w, d, 0.6f, 2.7f, groundFloor: true, storefront: false);
                acc.Box(0f, 3.25f, 0f, w + 0.35f, 0.24f, d + 0.35f, Cornice, Cornice);
                acc.GableRoof(w, d, 3.45f, 2.1f, 0.45f);
                // Stone chimney
                acc.Box(w * 0.28f, 3.8f, -d * 0.18f, 0.85f, 2.3f, 0.85f, Foundation, Accent);
                (colSize, colCenter) = (new Vector3(w, 5.4f, d), new Vector3(0f, 2.7f, 0f));
                break;
            }
            case BuildingArchetype.CottageLong:
            {
                float w = 9.0f, d = 6.0f;
                acc.Box(0f, -3.0f, 0f, w + 0.25f, 3.65f, d + 0.25f, Foundation, Foundation);
                acc.Story(w, d, 0.65f, 2.9f, groundFloor: true, storefront: false);
                acc.Box(0f, 3.55f, 0f, w + 0.22f, 0.22f, d + 0.22f, Belt, Belt);
                acc.Box(0f, 3.75f, 0f, w, 0.85f, d, Wall);
                acc.Box(0f, 4.55f, 0f, w + 0.40f, 0.26f, d + 0.40f, Cornice, Cornice);
                acc.GableRoof(w, d, 4.78f, 2.4f, 0.50f);
                // Porch awning & timber posts over front entrance
                acc.Box(-1.2f, 0.5f, d * 0.5f + 0.9f, 0.18f, 2.3f, 0.18f, Belt, Accent);
                acc.Box(1.2f, 0.5f, d * 0.5f + 0.9f, 0.18f, 2.3f, 0.18f, Belt, Accent);
                acc.Box(0f, 2.75f, d * 0.5f + 0.55f, 2.9f, 0.22f, 1.3f, Roof, Roof);
                acc.Box(-w * 0.30f, 5.0f, -d * 0.15f, 0.95f, 2.5f, 0.95f, Foundation, Accent);
                (colSize, colCenter) = (new Vector3(w, 6.8f, d), new Vector3(0f, 3.4f, 0f));
                break;
            }
            case BuildingArchetype.TownhouseNarrow:
            {
                float w = 6.0f, d = 7.0f;
                acc.Box(0f, -3.0f, 0f, w + 0.24f, 3.7f, d + 0.24f, Foundation, Foundation);
                acc.Story(w, d, 0.7f, 2.9f, groundFloor: true, storefront: false);
                acc.Box(0f, 3.60f, 0f, w + 0.24f, 0.24f, d + 0.24f, Belt, Belt);
                acc.Story(w, d, 3.84f, 2.8f, groundFloor: false, storefront: false);
                acc.Box(0f, 6.62f, 0f, w + 0.42f, 0.30f, d + 0.42f, Cornice, Cornice);
                acc.GableRoof(w, d, 6.90f, 2.2f, 0.42f);
                (colSize, colCenter) = (new Vector3(w, 8.8f, d), new Vector3(0f, 4.4f, 0f));
                break;
            }
            case BuildingArchetype.ShopCorner:
            {
                float w = 8.0f, d = 8.0f;
                acc.Box(0f, -3.0f, 0f, w + 0.25f, 3.6f, d + 0.25f, Foundation, Foundation);
                acc.Story(w, d, 0.6f, 3.2f, groundFloor: true, storefront: true);
                acc.Box(0f, 3.78f, 0f, w + 0.26f, 0.26f, d + 0.26f, Belt, Belt);
                acc.Story(w, d, 4.04f, 2.9f, groundFloor: false, storefront: false);
                acc.Box(0f, 6.92f, 0f, w + 0.48f, 0.34f, d + 0.48f, Cornice, Cornice);
                acc.HipRoof(w, d, 7.24f, 2.3f, 0.50f);
                (colSize, colCenter) = (new Vector3(w, 9.2f, d), new Vector3(0f, 4.6f, 0f));
                break;
            }
            case BuildingArchetype.Warehouse:
            {
                float w = 12.0f, d = 8.0f;
                acc.Box(0f, -3.0f, 0f, w + 0.30f, 3.8f, d + 0.30f, Foundation, Foundation);
                acc.Story(w, d, 0.8f, 4.4f, groundFloor: true, storefront: false);
                // Structural pilasters along the long walls
                for (int k = -1; k <= 1; k++)
                {
                    acc.Box(k * 3.8f, 0.8f, d * 0.5f + 0.14f, 0.55f, 4.4f, 0.32f, Foundation, Belt);
                    acc.Box(k * 3.8f, 0.8f, -d * 0.5f - 0.14f, 0.55f, 4.4f, 0.32f, Foundation, Belt);
                }
                acc.Box(0f, 5.18f, 0f, w + 0.45f, 0.32f, d + 0.45f, Cornice, Cornice);
                acc.GableRoof(w, d, 5.48f, 2.3f, 0.45f);
                // Rooftop clerestory monitor
                acc.Box(0f, 7.5f, 0f, w * 0.55f, 0.75f, 1.8f, Window, Accent);
                (colSize, colCenter) = (new Vector3(w, 7.8f, d), new Vector3(0f, 3.9f, 0f));
                break;
            }
            case BuildingArchetype.CityMidrise:
            {
                float w = 10.0f, d = 10.0f;
                acc.Box(0f, -3.0f, 0f, w + 0.30f, 3.7f, d + 0.30f, Foundation, Foundation);
                acc.Story(w, d, 0.7f, 3.3f, groundFloor: true, storefront: true);
                float y = 4.0f;
                for (int floor = 0; floor < 3; floor++)
                {
                    acc.Box(0f, y, 0f, w + 0.28f, 0.24f, d + 0.28f, Belt, Belt);
                    y += 0.24f;
                    acc.Story(w, d, y, 2.95f, groundFloor: false, storefront: false);
                    y += 2.95f;
                }
                acc.Box(0f, y, 0f, w + 0.56f, 0.40f, d + 0.56f, Cornice, Cornice);
                y += 0.40f;
                // Roof parapet wall + flat roof deck + mechanical penthouse
                acc.Box(0f, y, 0f, w + 0.12f, 0.75f, d + 0.12f, Foundation, Roof);
                acc.Box(-1.6f, y + 0.75f, -1.2f, 3.8f, 2.1f, 3.4f, Wall, Accent);
                (colSize, colCenter) = (new Vector3(w, y + 0.8f, d), new Vector3(0f, (y + 0.8f) * 0.5f, 0f));
                break;
            }
            case BuildingArchetype.StreetLamp:
            {
                acc.Box(0f, -1.0f, 0f, 0.36f, 1.55f, 0.36f, Foundation, Accent);
                acc.Box(0f, 0.55f, 0f, 0.14f, 3.65f, 0.14f, Accent, Accent);
                acc.Box(0f, 4.05f, 0.42f, 0.12f, 0.12f, 0.92f, Accent, Accent);
                // Warm lit lantern box
                acc.Box(0f, 3.65f, 0.78f, 0.34f, 0.42f, 0.34f, Window, Accent, new Vector4(1.0f, 0.88f, 0.62f, 1.0f));
                (colSize, colCenter) = (new Vector3(0.4f, 4.2f, 0.4f), new Vector3(0f, 2.1f, 0f));
                break;
            }
            case BuildingArchetype.MarketStall:
            {
                acc.Box(0f, -0.8f, 0f, 3.2f, 1.65f, 1.5f, Foundation, Belt);
                acc.Box(-1.45f, 0.85f, -0.62f, 0.14f, 1.85f, 0.14f, Belt, Accent);
                acc.Box(1.45f, 0.85f, -0.62f, 0.14f, 1.85f, 0.14f, Belt, Accent);
                acc.Box(-1.45f, 0.85f, 0.62f, 0.14f, 1.55f, 0.14f, Belt, Accent);
                acc.Box(1.45f, 0.85f, 0.62f, 0.14f, 1.55f, 0.14f, Belt, Accent);
                // Sloped striped awning canopy
                acc.Quad(new(-1.65f, 2.32f, 0.92f), new(1.65f, 2.32f, 0.92f), new(1.65f, 2.75f, -0.85f), new(-1.65f, 2.75f, -0.85f), 0.25f, 0.75f, Door);
                (colSize, colCenter) = (new Vector3(3.2f, 2.7f, 1.6f), new Vector3(0f, 1.35f, 0f));
                break;
            }
            default: // StoneWell
            {
                acc.Box(0f, -1.2f, 0f, 2.2f, 2.15f, 2.2f, Foundation, Foundation);
                acc.Box(-0.92f, 0.95f, 0f, 0.18f, 1.65f, 0.18f, Belt, Accent);
                acc.Box(0.92f, 0.95f, 0f, 0.18f, 1.65f, 0.18f, Belt, Accent);
                acc.GableRoof(2.2f, 1.6f, 2.55f, 0.85f, 0.22f);
                (colSize, colCenter) = (new Vector3(2.2f, 3.2f, 2.2f), new Vector3(0f, 1.6f, 0f));
                break;
            }
        }

        return (acc.Verts.ToArray(), acc.Indices.ToArray(), colSize, colCenter);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Conforming Road Ribbon & Intersection Hub Meshes (X-axis seamless road trim sheet!)
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>One sampled station along a terrain-conforming road polyline (in mesh-local coordinates).</summary>
    public readonly record struct RoadStation(Vector3 Position, Vector3 Up, Vector3 Right, float DistanceMeters);

    /// <summary>
    /// Builds a terrain-conforming road ribbon with crowned deck, beveled curbs/sidewalks (for Cobble/Asphalt),
    /// and sloped ground-hugging verges (-0.40 m skirt) so the road never floats on curved or sloped planet ground.
    /// U runs seamlessly along X (<c>distance / 4.0 m</c>).
    /// </summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildRoadRibbon(IReadOnlyList<RoadStation> stations, float width, RoadSurfaceKind surface)
    {
        if (stations.Count < 2) return (Array.Empty<Vertex>(), Array.Empty<uint>());
        var acc = new MeshAcc();
        var roadStrip = surface switch
        {
            RoadSurfaceKind.Asphalt => RoadAsphalt,
            RoadSurfaceKind.Cobble => RoadCobble,
            _ => RoadDirt
        };
        bool paved = surface != RoadSurfaceKind.Dirt;
        float halfRoad = MathF.Max(1.5f, width * 0.5f);
        float sidewalkW = paved ? 1.35f : 0f;
        float skirtW = 0.85f;
        float crownH = paved ? 0.24f : 0.16f;
        float edgeH = paved ? 0.18f : 0.11f;
        float swH = 0.31f;
        float skirtDrop = -0.55f;

        for (int i = 0; i < stations.Count - 1; i++)
        {
            var a = stations[i];
            var b = stations[i + 1];
            float u0 = a.DistanceMeters / TileMeters;
            float u1 = b.DistanceMeters / TileMeters;

            // Main crowned road surface (right->left winding produces +Up outward normals!)
            Vector3 aL = a.Position - a.Right * halfRoad + a.Up * edgeH;
            Vector3 aC = a.Position + a.Up * crownH;
            Vector3 aR = a.Position + a.Right * halfRoad + a.Up * edgeH;
            Vector3 bL = b.Position - b.Right * halfRoad + b.Up * edgeH;
            Vector3 bC = b.Position + b.Up * crownH;
            Vector3 bR = b.Position + b.Right * halfRoad + b.Up * edgeH;

            float vMid = (roadStrip.V0 + roadStrip.V1) * 0.5f;
            acc.Quad(aC, bC, bL, aL, u0, u1, new Strip(vMid, roadStrip.V1), flipV: true);
            acc.Quad(aR, bR, bC, aC, u0, u1, new Strip(roadStrip.V0, vMid), flipV: true);

            if (paved)
            {
                // Left curb + sidewalk + ground skirt
                Vector3 aLCurbTop = a.Position - a.Right * (halfRoad + 0.18f) + a.Up * swH;
                Vector3 bLCurbTop = b.Position - b.Right * (halfRoad + 0.18f) + b.Up * swH;
                Vector3 aLSwOut   = a.Position - a.Right * (halfRoad + 0.18f + sidewalkW) + a.Up * swH;
                Vector3 bLSwOut   = b.Position - b.Right * (halfRoad + 0.18f + sidewalkW) + b.Up * swH;
                Vector3 aLSkirt   = a.Position - a.Right * (halfRoad + 0.18f + sidewalkW + skirtW) + a.Up * skirtDrop;
                Vector3 bLSkirt   = b.Position - b.Right * (halfRoad + 0.18f + sidewalkW + skirtW) + b.Up * skirtDrop;

                acc.Quad(aL, bL, bLCurbTop, aLCurbTop, u0, u1, RoadCurb);
                acc.Quad(aLCurbTop, bLCurbTop, bLSwOut, aLSwOut, u0, u1, RoadSidewalk);
                acc.Quad(aLSwOut, bLSwOut, bLSkirt, aLSkirt, u0, u1, RoadCurb);

                // Right curb + sidewalk + ground skirt
                Vector3 aRCurbTop = a.Position + a.Right * (halfRoad + 0.18f) + a.Up * swH;
                Vector3 bRCurbTop = b.Position + b.Right * (halfRoad + 0.18f) + b.Up * swH;
                Vector3 aRSwOut   = a.Position + a.Right * (halfRoad + 0.18f + sidewalkW) + a.Up * swH;
                Vector3 bRSwOut   = b.Position + b.Right * (halfRoad + 0.18f + sidewalkW) + b.Up * swH;
                Vector3 aRSkirt   = a.Position + a.Right * (halfRoad + 0.18f + sidewalkW + skirtW) + a.Up * skirtDrop;
                Vector3 bRSkirt   = b.Position + b.Right * (halfRoad + 0.18f + sidewalkW + skirtW) + b.Up * skirtDrop;

                acc.Quad(aRCurbTop, bRCurbTop, bR, aR, u0, u1, RoadCurb);
                acc.Quad(aRSwOut, bRSwOut, bRCurbTop, aRCurbTop, u0, u1, RoadSidewalk);
                acc.Quad(aRSkirt, bRSkirt, bRSwOut, aRSwOut, u0, u1, RoadCurb);
            }
            else
            {
                // Soft sloping dirt verge skirts on left & right into planet terrain
                Vector3 aLSkirt = a.Position - a.Right * (halfRoad + skirtW) + a.Up * skirtDrop;
                Vector3 bLSkirt = b.Position - b.Right * (halfRoad + skirtW) + b.Up * skirtDrop;
                Vector3 aRSkirt = a.Position + a.Right * (halfRoad + skirtW) + a.Up * skirtDrop;
                Vector3 bRSkirt = b.Position + b.Right * (halfRoad + skirtW) + b.Up * skirtDrop;

                acc.Quad(aL, bL, bLSkirt, aLSkirt, u0, u1, RoadDirt);
                acc.Quad(aRSkirt, bRSkirt, bR, aR, u0, u1, RoadDirt);
            }
        }

        return (acc.Verts.ToArray(), acc.Indices.ToArray());
    }

    /// <summary>Builds a circular paved intersection / plaza hub disc that fuses road junctions cleanly on curved terrain.</summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildIntersectionHub(float radius, RoadSurfaceKind surface)
    {
        var acc = new MeshAcc();
        var strip = surface switch
        {
            RoadSurfaceKind.Asphalt => RoadAsphalt,
            RoadSurfaceKind.Cobble => RoadCobble,
            _ => RoadDirt
        };
        const int segs = 16;
        float rInner = MathF.Max(1.8f, radius);
        float rOuter = rInner + 0.9f;
        float hCenter = surface == RoadSurfaceKind.Dirt ? 0.18f : 0.27f;
        float hEdge = surface == RoadSurfaceKind.Dirt ? 0.12f : 0.20f;
        float hSkirt = -0.55f;
        Vector3 center = new(0f, hCenter, 0f);
        float vMid = (strip.V0 + strip.V1) * 0.5f;

        for (int i = 0; i < segs; i++)
        {
            float a0 = MathF.Tau * i / segs;
            float a1 = MathF.Tau * (i + 1) / segs;
            Vector3 p0 = new(MathF.Cos(a0) * rInner, hEdge, MathF.Sin(a0) * rInner);
            Vector3 p1 = new(MathF.Cos(a1) * rInner, hEdge, MathF.Sin(a1) * rInner);
            Vector3 s0 = new(MathF.Cos(a0) * rOuter, hSkirt, MathF.Sin(a0) * rOuter);
            Vector3 s1 = new(MathF.Cos(a1) * rOuter, hSkirt, MathF.Sin(a1) * rOuter);
            float u0 = (a0 * rInner) / TileMeters;
            float u1 = (a1 * rInner) / TileMeters;
            // Counter-clockwise upward (+Y): center -> p1 -> p0
            acc.Tri(center, p1, p0, new((u0 + u1) * 0.5f, vMid), new(u1, strip.V1), new(u0, strip.V1));
            acc.Quad(p1, s1, s0, p0, u0, u1, surface == RoadSurfaceKind.Dirt ? RoadDirt : RoadCurb);
        }

        return (acc.Verts.ToArray(), acc.Indices.ToArray());
    }
}
