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
    Asphalt = 2,
    Mud = 3
}

/// <summary>
/// Builds hollow, 100% enterable Old-World storybook modular buildings, real hinged oak doors, refractive breakable glass
/// window panes, street props, and terrain-conforming spherical road ribbons — all UV-unwrapped onto
/// <see cref="TrimSheetGenerator"/>'s X-axis seamless PBR trim sheets with SPOM/POM heightmaps.
/// </summary>
public static class SettlementMeshBuilder
{
    /// <summary>Meters per 1.0 U-tile along the seamless X axis of architectural trim sheets.</summary>
    public const float TileMeters = 4.0f;
    /// <summary>Meters per 1.0 U-tile for roads &amp; plazas (3.2 m matches 16x16 cobbles at ~20 cm each = true 1:1 rock aspect ratio!).</summary>
    public const float RoadTileMeters = 3.2f;
    private const float WallThick = 0.28f;
    private const float FloorY = 0.24f;
    private static readonly Vector4 White = Vector4.One;

    public readonly record struct ColliderBox(Vector3 Center, Vector3 Size);
    public readonly record struct DoorOpening(Vector3 HingeLocal, float Width, float Height, float YawDeg, bool Arched);
    public readonly record struct WindowOpening(Vector3 CenterLocal, float Width, float Height, float YawDeg);

    public sealed record BuildingSpec(
        Vertex[] Vertices,
        uint[] Indices,
        ColliderBox[] Colliders,
        DoorOpening[] Doors,
        WindowOpening[] Windows,
        uint[] SolidIndices,
        Staircase[] Stairs);

    /// <summary>A flight of stairs: where its first step begins and where it arrives, on the floors.</summary>
    public readonly record struct Staircase(Vector3 Foot, Vector3 Head);

    private readonly record struct Opening(float CenterS, float BottomY, float Width, float Height, bool IsDoor, bool Arched);

    private sealed class MeshAcc
    {
        public readonly List<Vertex> Verts = new(1024);
        public readonly List<uint> Indices = new(2048);
        public readonly List<ColliderBox> Colliders = new(32);
        public readonly List<DoorOpening> Doors = new(4);
        public readonly List<WindowOpening> Windows = new(16);
        /// <summary>Triangles of the slanted and round parts, which no box fits: a house collides with these as they are drawn.</summary>
        public readonly List<uint> Solid = new(512);
        public readonly List<Staircase> Stairs = new(2);
        public bool IsRoad;
        public bool IsGlass;

        private Vector2 SlotUV1(float vMid)
        {
            if (IsGlass) return Vector2.Zero;
            if (IsRoad)
            {
                int slot = vMid < 0.75f ? 0 : (vMid < 0.875f ? 1 : 2);
                return new Vector2((slot + 0.5f) / 3f, 0f);
            }
            int aSlot = vMid < 0.125f ? 2       // Roof (terracotta tiles)
                : vMid < 0.190f ? 1             // Cornice (carved dark timber / oak)
                : vMid < 0.440f ? 0             // Wall (warm ochre/apricot stucco)
                : vMid < 0.562f ? 6             // Interior cream plaster / wainscoting
                : vMid < 0.688f ? 5             // Oak planks (doors, floors, stairs, signs)
                : vMid < 0.752f ? 1             // Belt / timber beams & corbels
                : vMid < 0.938f ? 3             // Foundation honey-sandstone masonry
                : 4;                            // Accent wrought-iron metal
            return new Vector2((aSlot + 0.5f) / 7f, 0f);
        }

        /// <summary>
        /// Projects 3D local position onto an orthonormal tangent/bitangent pair in TRUE 1:1 physical meters
        /// (0.35 tiles/m) so SurfaceDetail (Plaster/Wood/Stone/Mud), EffectMasks, and Perlin height-blends NEVER stretch!
        /// </summary>
        private static Vector2 WorldMeterUV2(Vector3 pos, Vector3 n)
        {
            Vector3 refAx = MathF.Abs(n.Y) < 0.85f ? Vector3.UnitY : Vector3.UnitX;
            Vector3 tU = Vector3.Normalize(Vector3.Cross(refAx, n));
            Vector3 tV = Vector3.Cross(n, tU);
            return new Vector2(Vector3.Dot(pos, tU) * 0.38f, Vector3.Dot(pos, tV) * 0.38f);
        }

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
            var uv1 = SlotUV1((strip.V0 + strip.V1) * 0.5f);
            Verts.Add(new Vertex { Position = a, Normal = n, UV = new(u0, va), UV1 = uv1, UV2 = WorldMeterUV2(a, n), Color = col });
            Verts.Add(new Vertex { Position = b, Normal = n, UV = new(u1, va), UV1 = uv1, UV2 = WorldMeterUV2(b, n), Color = col });
            Verts.Add(new Vertex { Position = c, Normal = n, UV = new(u1, vb), UV1 = uv1, UV2 = WorldMeterUV2(c, n), Color = col });
            Verts.Add(new Vertex { Position = d, Normal = n, UV = new(u0, vb), UV1 = uv1, UV2 = WorldMeterUV2(d, n), Color = col });
            Indices.Add(s); Indices.Add(s + 1); Indices.Add(s + 2);
            Indices.Add(s); Indices.Add(s + 2); Indices.Add(s + 3);
        }

        public void QuadUV(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 uva, Vector2 uvb, Vector2 uvc, Vector2 uvd, Vector4? tint = null)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            float len = n.Length();
            if (len < 1e-6f) return;
            n /= len;
            uint s = (uint)Verts.Count;
            var col = tint ?? White;
            var uv1 = SlotUV1((uva.Y + uvb.Y + uvc.Y + uvd.Y) * 0.25f);
            Verts.Add(new Vertex { Position = a, Normal = n, UV = uva, UV1 = uv1, UV2 = WorldMeterUV2(a, n), Color = col });
            Verts.Add(new Vertex { Position = b, Normal = n, UV = uvb, UV1 = uv1, UV2 = WorldMeterUV2(b, n), Color = col });
            Verts.Add(new Vertex { Position = c, Normal = n, UV = uvc, UV1 = uv1, UV2 = WorldMeterUV2(c, n), Color = col });
            Verts.Add(new Vertex { Position = d, Normal = n, UV = uvd, UV1 = uv1, UV2 = WorldMeterUV2(d, n), Color = col });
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
            var uv1 = SlotUV1((uva.Y + uvb.Y + uvc.Y) / 3f);
            Verts.Add(new Vertex { Position = a, Normal = n, UV = uva, UV1 = uv1, UV2 = WorldMeterUV2(a, n), Color = col });
            Verts.Add(new Vertex { Position = b, Normal = n, UV = uvb, UV1 = uv1, UV2 = WorldMeterUV2(b, n), Color = col });
            Verts.Add(new Vertex { Position = c, Normal = n, UV = uvc, UV1 = uv1, UV2 = WorldMeterUV2(c, n), Color = col });
            Indices.Add(s); Indices.Add(s + 1); Indices.Add(s + 2);
        }

        /// <summary>Solid axis-aligned box with horizontal X-seamless strip wrapped around all 4 sides and optional top/bottom.</summary>
        public void Box(float cx, float y0, float cz, float w, float h, float d, Strip sideStrip, Strip? topStrip = null, Vector4? tint = null, bool bottom = false, bool collide = false)
        {
            float x0 = cx - w * 0.5f, x1 = cx + w * 0.5f;
            float z0 = cz - d * 0.5f, z1 = cz + d * 0.5f;
            float y1 = y0 + h;
            float uw = w / TileMeters, ud = d / TileMeters;
            Quad(new(x0, y0, z1), new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1), 0f, uw, sideStrip, tint);
            Quad(new(x1, y0, z1), new(x1, y0, z0), new(x1, y1, z0), new(x1, y1, z1), uw, uw + ud, sideStrip, tint);
            Quad(new(x1, y0, z0), new(x0, y0, z0), new(x0, y1, z0), new(x1, y1, z0), uw + ud, uw * 2f + ud, sideStrip, tint);
            Quad(new(x0, y0, z0), new(x0, y0, z1), new(x0, y1, z1), new(x0, y1, z0), uw * 2f + ud, (uw + ud) * 2f, sideStrip, tint);
            if (topStrip is { } ts)
                Quad(new(x0, y1, z1), new(x1, y1, z1), new(x1, y1, z0), new(x0, y1, z0), 0f, uw, ts, tint);
            if (bottom)
                Quad(new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1), 0f, uw, sideStrip, tint);
            if (collide)
                Colliders.Add(new ColliderBox(new(cx, y0 + h * 0.5f, cz), new(w, h, d)));
        }

        /// <summary>
        /// Emits one thick double-sided wall with real physical cutout openings for hinged doors and breakable glass windows,
        /// deep interior reveals, carved sills/lintels, wrought-iron cross mullions, and exact non-blocking compound colliders!
        /// </summary>
        public void PiercedWall(
            Vector3 wallCenterBase,
            Vector3 outNormal,
            float yawDeg,
            float length,
            float yBottom,
            float yTop,
            float thickness,
            Opening[] openings,
            Strip extStrip,
            Strip intStrip,
            bool addColliders = true)
        {
            Vector3 rightV = Vector3.Cross(Vector3.UnitY, outNormal);
            Vector3 halfIn = -outNormal * (thickness * 0.5f);
            Vector3 halfOut = outNormal * (thickness * 0.5f);

            // Helper to convert (s, y, depthOff) -> 3D building local point (depthOff = 0 is wall centerline)
            Vector3 Pt(float s, float y, float d) => wallCenterBase + rightV * s + Vector3.UnitY * y + outNormal * d;

            void SolidPatch(float s0, float s1, float y0, float y1, bool collide)
            {
                if (s1 - s0 < 0.03f || y1 - y0 < 0.03f) return;
                float u0 = (s0 + length * 0.5f) / TileMeters;
                float u1 = (s1 + length * 0.5f) / TileMeters;
                // Sub-slice V proportionally inside the strip so walls look continuous around openings!
                float vFrac0 = Math.Clamp((y0 - yBottom) / MathF.Max(0.1f, yTop - yBottom), 0f, 1f);
                float vFrac1 = Math.Clamp((y1 - yBottom) / MathF.Max(0.1f, yTop - yBottom), 0f, 1f);
                var extSub = new Strip(extStrip.V1 - (extStrip.V1 - extStrip.V0) * vFrac1, extStrip.V1 - (extStrip.V1 - extStrip.V0) * vFrac0);
                var intSub = new Strip(intStrip.V1 - (intStrip.V1 - intStrip.V0) * vFrac1, intStrip.V1 - (intStrip.V1 - intStrip.V0) * vFrac0);

                // Exterior face (+outNormal)
                Quad(Pt(s0, y0, thickness * 0.5f), Pt(s1, y0, thickness * 0.5f), Pt(s1, y1, thickness * 0.5f), Pt(s0, y1, thickness * 0.5f), u0, u1, extSub);
                // Interior face (-outNormal)
                Quad(Pt(s1, y0, -thickness * 0.5f), Pt(s0, y0, -thickness * 0.5f), Pt(s0, y1, -thickness * 0.5f), Pt(s1, y1, -thickness * 0.5f), u0, u1, intSub);

                if (collide && addColliders)
                {
                    Vector3 c = Pt((s0 + s1) * 0.5f, (y0 + y1) * 0.5f, 0f);
                    float span = s1 - s0;
                    float h = y1 - y0;
                    bool alongX = MathF.Abs(rightV.X) > 0.5f;
                    Vector3 sz = alongX ? new Vector3(span, h, thickness) : new Vector3(thickness, h, span);
                    Colliders.Add(new ColliderBox(c, sz));
                }
            }

            // Sort openings left-to-right along s
            var sorted = openings.OrderBy(o => o.CenterS).ToArray();
            float cursor = -length * 0.5f;
            float endS = length * 0.5f;

            foreach (var op in sorted)
            {
                float o0 = Math.Clamp(op.CenterS - op.Width * 0.5f, cursor + 0.12f, endS - 0.12f);
                float o1 = Math.Clamp(op.CenterS + op.Width * 0.5f, o0 + 0.35f, endS - 0.12f);
                float oy0 = Math.Clamp(op.BottomY, yBottom, yTop - 0.4f);
                float oy1 = Math.Clamp(op.BottomY + op.Height, oy0 + 0.4f, yTop - 0.14f);

                // Solid pier to the left of opening
                SolidPatch(cursor, o0, yBottom, yTop, collide: true);
                // Sill wall below window (none if floor-level door)
                if (oy0 > yBottom + 0.04f)
                    SolidPatch(o0, o1, yBottom, oy0, collide: true);
                // Lintel header wall above opening
                if (oy1 < yTop - 0.04f)
                    SolidPatch(o0, o1, oy1, yTop, collide: true);

                // Interior jamb, sill, and header reveal faces so wall thickness (0.28 m) reads crisply!
                float hd = thickness * 0.5f;
                // Left jamb (facing +rightV)
                Quad(Pt(o0, oy0, -hd), Pt(o0, oy0, hd), Pt(o0, oy1, hd), Pt(o0, oy1, -hd), 0f, thickness / TileMeters, Belt);
                // Right jamb (facing -rightV)
                Quad(Pt(o1, oy0, hd), Pt(o1, oy0, -hd), Pt(o1, oy1, -hd), Pt(o1, oy1, hd), 0f, thickness / TileMeters, Belt);
                // Top soffit reveal (facing -Y)
                Quad(Pt(o0, oy1, hd), Pt(o1, oy1, hd), Pt(o1, oy1, -hd), Pt(o0, oy1, -hd), 0f, (o1 - o0) / TileMeters, Belt);
                // Bottom sill reveal (facing +Y)
                if (!op.IsDoor)
                    Quad(Pt(o0, oy0, -hd), Pt(o1, oy0, -hd), Pt(o1, oy0, hd), Pt(o0, oy0, hd), 0f, (o1 - o0) / TileMeters, Foundation);

                // Decorative architectural surround + record opening for real Door / Glass entity!
                float opW = o1 - o0;
                float opH = oy1 - oy0;
                float opMid = (o0 + o1) * 0.5f;

                if (op.IsDoor)
                {
                    // Carved timber/stone door jambs & arched lintel hood
                    OrientedBox(Pt(o0 - 0.07f, oy0 + opH * 0.5f, hd + 0.04f), rightV, outNormal, 0.14f, opH + 0.12f, 0.12f, Belt);
                    OrientedBox(Pt(o1 + 0.07f, oy0 + opH * 0.5f, hd + 0.04f), rightV, outNormal, 0.14f, opH + 0.12f, 0.12f, Belt);
                    OrientedBox(Pt(opMid, oy1 + 0.09f, hd + 0.07f), rightV, outNormal, opW + 0.34f, 0.18f, 0.18f, Cornice);
                    if (op.Arched)
                    {
                        // Arched top corner spandrels + keystone trim (like the storybook arched door!)
                        OrientedBox(Pt(opMid, oy1 + 0.22f, hd + 0.08f), rightV, outNormal, opW * 0.65f, 0.14f, 0.18f, Cornice);
                        OrientedBox(Pt(opMid, oy1 + 0.26f, hd + 0.11f), rightV, outNormal, 0.26f, 0.22f, 0.14f, Foundation);
                    }
                    // Stone doorstep threshold just outside doorway (walkable, slightly beveled)
                    OrientedBox(Pt(opMid, oy0 * 0.5f, hd + 0.30f), rightV, outNormal, opW + 0.36f, oy0, 0.62f, Foundation, collide: false);
                    // Solid walkable intermediate stone entry step (top at 55% FloorY, anchored deep into ground) so feet
                    // step smoothly onto the stone doorstep instead of sinking into grass and hitting the foundation plinth!
                    bool doorAlongX = MathF.Abs(rightV.X) > 0.5f;
                    float stepTop = oy0 * 0.55f;
                    float stepDepth = 1.6f + stepTop;
                    Vector3 stepCenter = Pt(opMid, stepTop - stepDepth * 0.5f, hd + 0.44f);
                    Colliders.Add(new ColliderBox(stepCenter, doorAlongX ? new Vector3(opW + 0.32f, stepDepth, 0.72f) : new Vector3(0.72f, stepDepth, opW + 0.32f)));

                    // Record hinge at left jamb (o0, oy0, centerline)
                    Doors.Add(new DoorOpening(Pt(o0, oy0, 0f), opW, opH, yawDeg, op.Arched));
                }
                else
                {
                    // Carved protruding stone window sill + thick wooden lintel + dark wrought-iron cross mullions!
                    OrientedBox(Pt(opMid, oy0 - 0.05f, hd + 0.09f), rightV, outNormal, opW + 0.28f, 0.13f, 0.24f, Foundation);
                    OrientedBox(Pt(opMid, oy1 + 0.06f, hd + 0.06f), rightV, outNormal, opW + 0.26f, 0.14f, 0.18f, Belt);
                    OrientedBox(Pt(o0 - 0.04f, oy0 + opH * 0.5f, hd + 0.03f), rightV, outNormal, 0.09f, opH, 0.10f, Belt);
                    OrientedBox(Pt(o1 + 0.04f, oy0 + opH * 0.5f, hd + 0.03f), rightV, outNormal, 0.09f, opH, 0.10f, Belt);
                    if (op.Arched)
                    {
                        OrientedBox(Pt(opMid, oy1 + 0.16f, hd + 0.07f), rightV, outNormal, opW * 0.64f, 0.12f, 0.16f, Foundation);
                        OrientedBox(Pt(opMid, oy1 + 0.20f, hd + 0.10f), rightV, outNormal, 0.22f, 0.18f, 0.14f, Foundation);
                    }
                    // Delicate 3D leaded-window crossbars (thin iron mullions framing the real glass pane)
                    OrientedBox(Pt(opMid, oy0 + opH * 0.5f, 0.02f), rightV, outNormal, 0.045f, opH - 0.04f, 0.055f, Accent);
                    OrientedBox(Pt(opMid, oy0 + opH * 0.55f, 0.02f), rightV, outNormal, opW - 0.04f, 0.045f, 0.055f, Accent);

                    Windows.Add(new WindowOpening(Pt(opMid, oy0 + opH * 0.5f, 0f), opW - 0.02f, opH - 0.02f, yawDeg));
                }

                cursor = o1;
            }

            // Final solid pier to the right of the last opening
            SolidPatch(cursor, endS, yBottom, yTop, collide: true);
        }

        /// <summary>Box oriented along a wall's (rightV, UnitY, outNormal) basis (used for sills, lintels, brackets, signs).</summary>
        public void OrientedBox(Vector3 center, Vector3 rightV, Vector3 outNormal, float w, float h, float d, Strip strip, bool collide = false)
        {
            Vector3 rx = rightV * (w * 0.5f);
            Vector3 ry = Vector3.UnitY * (h * 0.5f);
            Vector3 rz = outNormal * (d * 0.5f);
            float uw = w / TileMeters, ud = d / TileMeters;

            Vector3 p000 = center - rx - ry - rz;
            Vector3 p100 = center + rx - ry - rz;
            Vector3 p110 = center + rx + ry - rz;
            Vector3 p010 = center - rx + ry - rz;
            Vector3 p001 = center - rx - ry + rz;
            Vector3 p101 = center + rx - ry + rz;
            Vector3 p111 = center + rx + ry + rz;
            Vector3 p011 = center - rx + ry + rz;

            Quad(p001, p101, p111, p011, 0f, uw, strip); // +out
            Quad(p101, p100, p110, p111, 0f, ud, strip); // +right
            Quad(p100, p000, p010, p110, 0f, uw, strip); // -out
            Quad(p000, p001, p011, p010, 0f, ud, strip); // -right
            Quad(p011, p111, p110, p010, 0f, uw, strip); // +Y
            Quad(p000, p100, p101, p001, 0f, uw, strip); // -Y

            if (collide)
            {
                bool alongX = MathF.Abs(rightV.X) > 0.5f;
                Colliders.Add(new ColliderBox(center, alongX ? new Vector3(w, h, d) : new Vector3(d, h, w)));
            }
        }

        /// <summary>Builds a complete hollow 4-walled enterable story with exposed timber interior ceiling beams.</summary>
        public void HollowStory(
            float w, float d, float y0, float h,
            Opening[] front, Opening[] back, Opening[] right, Opening[] left,
            bool addCeilingBeams = true, Flight? stairs = null)
        {
            float t = WallThick;
            float y1 = y0 + h;
            PiercedWall(new(0f, 0f,  d * 0.5f - t * 0.5f),  Vector3.UnitZ, 0f,   w,     y0, y1, t, front, Wall, Window);
            PiercedWall(new(0f, 0f, -d * 0.5f + t * 0.5f), -Vector3.UnitZ, 180f, w,     y0, y1, t, back,  Wall, Window);
            PiercedWall(new( w * 0.5f - t * 0.5f, 0f, 0f),  Vector3.UnitX, 90f,  d - t * 2f, y0, y1, t, right, Wall, Window);
            PiercedWall(new(-w * 0.5f + t * 0.5f, 0f, 0f), -Vector3.UnitX, 270f, d - t * 2f, y0, y1, t, left,  Wall, Window);

            // Corner vertical dark-oak structural quoins + horizontal timber sill/eave beams (true 3D wood framing!)
            float qx = w * 0.5f + 0.02f, qz = d * 0.5f + 0.02f;
            Box( qx, y0,  qz, 0.22f, h, 0.22f, Belt);
            Box(-qx, y0,  qz, 0.22f, h, 0.22f, Belt);
            Box( qx, y0, -qz, 0.22f, h, 0.22f, Belt);
            Box(-qx, y0, -qz, 0.22f, h, 0.22f, Belt);
            // Horizontal dark-oak timber stringers along top & bottom of every story
            Box(0f, y0,            qz + 0.01f, w + 0.14f, 0.15f, 0.14f, Belt);
            Box(0f, y1 - 0.16f,    qz + 0.01f, w + 0.14f, 0.16f, 0.14f, Belt);
            Box(0f, y0,           -qz - 0.01f, w + 0.14f, 0.15f, 0.14f, Belt);
            Box(0f, y1 - 0.16f,   -qz - 0.01f, w + 0.14f, 0.16f, 0.14f, Belt);
            Box( qx + 0.01f, y0,          0f, 0.14f, 0.15f, d + 0.14f, Belt);
            Box( qx + 0.01f, y1 - 0.16f,  0f, 0.14f, 0.16f, d + 0.14f, Belt);
            Box(-qx - 0.01f, y0,          0f, 0.14f, 0.15f, d + 0.14f, Belt);
            Box(-qx - 0.01f, y1 - 0.16f,  0f, 0.14f, 0.16f, d + 0.14f, Belt);

            if (addCeilingBeams)
            {
                int beamCount = Math.Max(2, (int)(w / 2.2f));
                for (int i = 0; i < beamCount; i++)
                {
                    float bx = -w * 0.36f + (w * 0.72f) * (beamCount == 1 ? 0.5f : (float)i / (beamCount - 1));
                    if (stairs is { } flight && bx > flight.Left - 0.09f && bx < flight.Right + 0.09f) continue;
                    Box(bx, y1 - 0.20f, 0f, 0.18f, 0.20f, d - t * 2f, Belt, Belt, bottom: true);
                }
            }
        }

        /// <summary>Row of carved timber corbel brackets underneath a cantilevered jettied upper story (storybook overhang!).</summary>
        public void CorbelRow(float w, float d, float yUnder, int countFront, int countSide)
        {
            for (int i = 0; i < countFront; i++)
            {
                float x = -w * 0.44f + (w * 0.88f) * (countFront == 1 ? 0.5f : (float)i / (countFront - 1));
                Box(x, yUnder - 0.42f,  d * 0.5f + 0.14f, 0.16f, 0.42f, 0.34f, Belt, Belt, bottom: true);
                Box(x, yUnder - 0.24f,  d * 0.5f + 0.28f, 0.14f, 0.24f, 0.22f, Cornice, Cornice, bottom: true);
                Box(x, yUnder - 0.42f, -d * 0.5f - 0.14f, 0.16f, 0.42f, 0.34f, Belt, Belt, bottom: true);
            }
            for (int i = 0; i < countSide; i++)
            {
                float z = -d * 0.42f + (d * 0.84f) * (countSide == 1 ? 0.5f : (float)i / (countSide - 1));
                Box( w * 0.5f + 0.14f, yUnder - 0.42f, z, 0.34f, 0.42f, 0.16f, Belt, Belt, bottom: true);
                Box(-w * 0.5f - 0.14f, yUnder - 0.42f, z, 0.34f, 0.42f, 0.16f, Belt, Belt, bottom: true);
            }
        }

        /// <summary>Projecting timber-framed bay window (oriel) jutting out on carved brackets with a barrel-tile rooflet (right side of reference!).</summary>
        public void BayWindowOriel(float cx, float yBase, float zWallOut, float bw, float bh, float proj)
        {
            float cz = zWallOut + proj * 0.5f;
            // Carved wooden corbel brackets supporting the cantilevered oriel
            Box(cx - bw * 0.36f, yBase - 0.50f, zWallOut + proj * 0.32f, 0.16f, 0.52f, proj * 0.72f, Belt, Belt, bottom: true);
            Box(cx + bw * 0.36f, yBase - 0.50f, zWallOut + proj * 0.32f, 0.16f, 0.52f, proj * 0.72f, Belt, Belt, bottom: true);
            // Underside timber deck
            Box(cx, yBase, cz, bw + 0.12f, 0.18f, proj + 0.08f, Belt, Belt, bottom: true);
            // Timber posts + lower apron panel
            Box(cx, yBase + 0.18f, zWallOut + proj - 0.10f, bw, 0.62f, 0.18f, Wall, Belt, collide: true);
            Box(cx - bw * 0.5f + 0.09f, yBase + 0.18f, cz, 0.18f, bh, proj, Belt, Belt, collide: true);
            Box(cx + bw * 0.5f - 0.09f, yBase + 0.18f, cz, 0.18f, bh, proj, Belt, Belt, collide: true);
            // Cross mullions & real refractive glass pane on the front of the oriel!
            float winH = bh - 0.78f;
            float winY = yBase + 0.80f;
            Box(cx, winY + winH * 0.5f, zWallOut + proj - 0.04f, 0.06f, winH, 0.07f, Accent);
            Box(cx, winY + winH * 0.55f, zWallOut + proj - 0.04f, bw - 0.20f, 0.06f, 0.07f, Accent);
            Windows.Add(new WindowOpening(new(cx, winY + winH * 0.5f, zWallOut + proj - 0.06f), bw - 0.24f, winH - 0.04f, 0f));
            // Sloped scalloped barrel-tile pent rooflet over the oriel
            float yRoof = yBase + bh + 0.16f;
            float hw = bw * 0.5f + 0.24f;
            RoofSlab(new(cx - hw, yRoof - 0.12f, zWallOut + proj + 0.28f), new(cx + hw, yRoof - 0.12f, zWallOut + proj + 0.28f),
                new(cx + hw, yRoof + 0.65f, zWallOut - 0.05f), new(cx - hw, yRoof + 0.65f, zWallOut - 0.05f), 0f, (hw * 2f) / TileMeters, Roof);
            // Underside eave trim
            Box(cx, yRoof - 0.16f, cz, bw + 0.30f, 0.12f, proj + 0.20f, Cornice, bottom: true);
        }

        /// <summary>Arched timber porch canopy with carved curved brackets over a window or doorway (center of reference!).</summary>
        public void ArchedPorchHood(float cx, float yTop, float zWallOut, float spanW, float proj)
        {
            // Left & right carved brackets
            Box(cx - spanW * 0.44f, yTop - 0.65f, zWallOut + proj * 0.45f, 0.16f, 0.65f, proj * 0.9f, Belt, bottom: true);
            Box(cx + spanW * 0.44f, yTop - 0.65f, zWallOut + proj * 0.45f, 0.16f, 0.65f, proj * 0.9f, Belt, bottom: true);
            // Timber arch beam
            Box(cx, yTop - 0.10f, zWallOut + proj * 0.5f, spanW, 0.18f, proj, Cornice, bottom: true);
            // Sloped terracotta canopy roof
            float hw = spanW * 0.5f + 0.18f;
            RoofSlab(new(cx - hw, yTop + 0.02f, zWallOut + proj + 0.18f), new(cx + hw, yTop + 0.02f, zWallOut + proj + 0.18f),
                new(cx + hw, yTop + 0.72f, zWallOut - 0.04f), new(cx - hw, yTop + 0.72f, zWallOut - 0.04f), 0f, (hw * 2f) / TileMeters, Roof);
        }

        /// <summary>
        /// Square turret over the front right corner of a house, with a window to each street. Only what stands outside of the house
        /// is built: inside is the room as it was.
        /// </summary>
        public void CornerTurret(float houseX, float houseZ, float cx, float cz, float size, float yBase, float height, float belowX, float belowZ)
        {
            float h = size * 0.5f, x0 = cx - h, x1 = cx + h, z0 = cz - h, z1 = cz + h, t = WallThick;
            var window = new[] { new Opening(0f, yBase + 1.15f, size - 0.95f, 1.45f, IsDoor: false, Arched: true) };
            PiercedWall(new(cx, 0f, z1 - t * 0.5f), Vector3.UnitZ, 0f, size, yBase, yBase + height, t, window, Wall, Window);
            PiercedWall(new(x1 - t * 0.5f, 0f, cz), Vector3.UnitX, 90f, size, yBase, yBase + height, t, window, Wall, Window);
            Box(x0 + t * 0.5f, yBase, (houseZ + z1 - t) * 0.5f, t, height, z1 - t - houseZ, Wall, Belt, collide: true);
            Box((houseX + x1 - t) * 0.5f, yBase, z0 + t * 0.5f, x1 - t - houseX, height, t, Wall, Belt, collide: true);
            // Floor around the corner of the story below
            Box(cx, yBase, (belowZ + z1) * 0.5f, size + 0.10f, 0.16f, z1 - belowZ + 0.10f, Belt, Door, bottom: true, collide: true);
            Box((belowX + x1) * 0.5f, yBase, (z0 + belowZ) * 0.5f, x1 - belowX + 0.10f, 0.16f, belowZ - z0, Belt, Door, bottom: true, collide: true);
            // Corner posts
            Box(x1, yBase, z1, 0.20f, height, 0.20f, Belt);
            Box(x0, yBase, z1, 0.18f, height, 0.18f, Belt);
            Box(x1, yBase, z0, 0.18f, height, 0.18f, Belt);
        }

        /// <summary>Steep 8-sided scalloped terracotta conical turret roof (straight from the reference painting!).</summary>
        public void ConicalTurret(float cx, float yBase, float cz, float radius, float height)
        {
            const int segs = 10;
            Vector3 apex = new(cx, yBase + height, cz), middle = new(cx, yBase, cz);
            int first = Indices.Count;
            for (int i = 0; i < segs; i++)
            {
                float a0 = MathF.Tau * i / segs;
                float a1 = MathF.Tau * (i + 1) / segs;
                Vector3 p0 = new(cx + MathF.Cos(a0) * radius, yBase, cz + MathF.Sin(a0) * radius);
                Vector3 p1 = new(cx + MathF.Cos(a1) * radius, yBase, cz + MathF.Sin(a1) * radius);
                float u0 = (a0 * radius) / TileMeters;
                float u1 = (a1 * radius) / TileMeters;
                // Outward-facing roof cone triangle (p1 -> p0 -> apex points radially out & up!)
                Tri(p1, p0, apex, new(u1, Roof.V1), new(u0, Roof.V1), new((u0 + u1) * 0.5f, Roof.V0));
                // Boards under the eaves
                Tri(p0, p1, middle, new(u0, Door.V1), new(u1, Door.V1), new((u0 + u1) * 0.5f, Door.V0));
            }
            MarkSolid(first);
            // Wrought-iron finial spire at tip
            Box(cx, yBase + height - 0.05f, cz, 0.12f, 0.65f, 0.12f, Accent, Accent);
            Box(cx, yBase + height + 0.35f, cz, 0.24f, 0.22f, 0.24f, Accent, Accent);
        }

        private const float RoofThick = 0.16f;

        /// <summary>
        /// A slab of roof: tiles on top, boards under it and its edges closed, so that it looks solid at the eaves and around a dormer.
        /// <paramref name="c"/> and <paramref name="d"/> may be one point at the end of a hip.
        /// </summary>
        private void RoofSlab(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float u0, float u1, Strip tiles)
        {
            Vector3 drop = new(0f, -RoofThick, 0f);
            int first = Indices.Count;
            void Face(Vector3 p, Vector3 q, Vector3 r, Vector3 s, Strip strip, float v0, float v1)
            {
                if ((r - s).LengthSquared() > 1e-6f) Quad(p, q, r, s, v0, v1, strip);
                else Tri(p, q, r, new(v0, strip.V1), new(v1, strip.V1), new((v0 + v1) * 0.5f, strip.V0));
            }
            Face(a, b, c, d, tiles, u0, u1);
            if ((c - d).LengthSquared() > 1e-6f) Quad(b + drop, a + drop, d + drop, c + drop, u0, u1, Door);
            else Tri(b + drop, a + drop, c + drop, new(u0, Door.V1), new(u1, Door.V1), new((u0 + u1) * 0.5f, Door.V0));
            void Edge(Vector3 p, Vector3 q)
            {
                if ((p - q).LengthSquared() > 1e-6f) Quad(p + drop, q + drop, q, p, 0f, (q - p).Length() / TileMeters, Cornice);
            }
            Edge(a, b); Edge(b, c); Edge(c, d); Edge(d, a);
            MarkSolid(first);
        }

        /// <summary>Everything drawn since <paramref name="firstIndex"/> collides as it is drawn.</summary>
        private void MarkSolid(int firstIndex) => Solid.AddRange(Indices.GetRange(firstIndex, Indices.Count - firstIndex));

        /// <summary>
        /// Closes the walls of a <paramref name="w"/> by <paramref name="d"/> story from its top at <paramref name="yWall"/> up to the
        /// roof, whose top is <paramref name="roofAt"/>: the strip under the eaves and the gables.
        /// </summary>
        private void RoofWalls(float w, float d, float yWall, Func<float, float, float> roofAt)
        {
            const int parts = 16;
            int first = Indices.Count;
            void Side(Vector3 from, Vector3 to, Vector3 outward)
            {
                // The top of the wall ends inside the roof slab.
                float High(Vector3 p) => MathF.Max(yWall, roofAt(p.X, p.Z) - RoofThick * 0.5f);
                float highest = 0f;
                for (int i = 0; i <= parts; i++) highest = MathF.Max(highest, High(Vector3.Lerp(from, to, (float)i / parts)) - yWall);
                if (highest < 0.02f) return;
                float length = (to - from).Length();
                for (int i = 0; i < parts; i++)
                {
                    float s0 = (float)i / parts, s1 = (float)(i + 1) / parts;
                    Vector3 p0 = Vector3.Lerp(from, to, s0) with { Y = yWall - 0.04f }, p1 = Vector3.Lerp(from, to, s1) with { Y = yWall - 0.04f };
                    Vector3 q0 = p0 with { Y = High(p0) }, q1 = p1 with { Y = High(p1) };
                    Panel(p0, p1, q1, q0, Wall, s0, s1);
                    Vector3 inward = -outward * WallThick;
                    Panel(p1 + inward, p0 + inward, q0 + inward, q1 + inward, Window, s1, s0);

                    void Panel(Vector3 a, Vector3 b, Vector3 c, Vector3 e, Strip strip, float ua, float ub)
                    {
                        float V(float y) => strip.V1 - (strip.V1 - strip.V0) * Math.Clamp((y - yWall) / MathF.Max(highest, 2.5f), 0f, 1f);
                        float u0 = ua * length / TileMeters, u1 = ub * length / TileMeters;
                        QuadUV(a, b, c, e, new(u0, V(a.Y)), new(u1, V(b.Y)), new(u1, V(c.Y)), new(u0, V(e.Y)));
                    }
                }
            }
            float x = w * 0.5f, z = d * 0.5f;
            Side(new(-x, 0f, z), new(x, 0f, z), Vector3.UnitZ);
            Side(new(x, 0f, -z), new(-x, 0f, -z), -Vector3.UnitZ);
            Side(new(x, 0f, z), new(x, 0f, -z), Vector3.UnitX);
            Side(new(-x, 0f, -z), new(-x, 0f, z), -Vector3.UnitX);
            MarkSolid(first);
        }

        public readonly record struct DormerCut(float CenterX, float Width);

        /// <summary>
        /// Builds a hollow gable roof dormer protruding cleanly through a real cut opening in a sloped roof,
        /// with open attic plank floor, double-sided cheeks, real breakable glass window, and gable rooflet!
        /// </summary>
        private void EmitDormerInOpening(float cx, float dw, float ySill, float zSill, float yTop, float slope)
        {
            float hw = dw * 0.5f;
            float dh = MathF.Max(1.05f, yTop - ySill);
            float zFront = zSill + 0.14f;
            float yEave = ySill + dh;
            // Where the roof of the house is as high as the point: there the dormer ends in it.
            float Meets(float y) => MathF.Max(0.02f, zSill - (y - ySill) / slope);
            int first = Indices.Count;

            // Cheeks between the roof of the house and the roof of the dormer
            const float cheekT = 0.14f;
            foreach (float side in new[] { -1f, 1f })
            {
                float xo = cx + side * hw, xi = cx + side * (hw - cheekT), zEnd = Meets(yEave);
                float u = (zFront - zEnd) / TileMeters, yLow = ySill - RoofThick;
                Vector3 P(float x, float y, float z) => new(x, y, z);
                if (side > 0f)
                {
                    Quad(P(xo, yLow, zFront), P(xo, yLow, zSill), P(xo, yEave, zEnd), P(xo, yEave, zFront), 0f, u, Wall);
                    Quad(P(xi, yLow, zSill), P(xi, yLow, zFront), P(xi, yEave, zFront), P(xi, yEave, zEnd), 0f, u, Window);
                }
                else
                {
                    Quad(P(xo, yLow, zSill), P(xo, yLow, zFront), P(xo, yEave, zFront), P(xo, yEave, zEnd), 0f, u, Wall);
                    Quad(P(xi, yLow, zFront), P(xi, yLow, zSill), P(xi, yEave, zEnd), P(xi, yEave, zFront), 0f, u, Window);
                }
            }
            // Carved stone sill, dark oak header & side posts framing the real cutout glass window
            Box(cx, ySill, zFront + 0.04f, dw + 0.18f, 0.13f, 0.22f, Foundation);
            Box(cx, ySill + dh - 0.12f, zFront + 0.03f, dw + 0.18f, 0.13f, 0.20f, Belt);
            Box(cx - hw + 0.09f, ySill + 0.12f, zFront + 0.02f, 0.10f, dh - 0.24f, 0.12f, Belt);
            Box(cx + hw - 0.09f, ySill + 0.12f, zFront + 0.02f, 0.10f, dh - 0.24f, 0.12f, Belt);
            // Thin wrought-iron mullions + real GlassPass pane looking straight into the hollow attic!
            float winW = dw - 0.32f;
            float winH = dh - 0.28f;
            float winY = ySill + 0.13f + winH * 0.5f;
            Box(cx, winY - winH * 0.5f, zFront - 0.01f, 0.045f, winH, 0.055f, Accent);
            Box(cx, winY - 0.02f, zFront - 0.01f, winW, 0.045f, 0.055f, Accent);
            Windows.Add(new WindowOpening(new(cx, winY, zFront - 0.02f), winW, winH, 0f));

            // Gable roof of the dormer, back to where it meets the roof of the house
            float yPeak = MathF.Min(yEave + 0.68f, ySill + (zSill - 0.10f) * slope);
            float rhw = hw + 0.24f, yLowEave = yEave - 0.05f, zOut = zFront + 0.20f;
            float zEaveEnd = Meets(yLowEave) - 0.03f, zPeakEnd = Meets(yPeak) - 0.03f;
            float uRoof = (zOut - zEaveEnd) / TileMeters;
            RoofSlab(new(cx - rhw, yLowEave, zEaveEnd), new(cx - rhw, yLowEave, zOut), new(cx, yPeak, zOut), new(cx, yPeak, zPeakEnd), 0f, uRoof, Roof);
            RoofSlab(new(cx + rhw, yLowEave, zOut), new(cx + rhw, yLowEave, zEaveEnd), new(cx, yPeak, zPeakEnd), new(cx, yPeak, zOut), 0f, uRoof, Roof);
            // Front gable pediment triangle above dormer window
            Tri(new(cx - hw, ySill + dh, zFront), new(cx + hw, ySill + dh, zFront), new(cx, yPeak, zFront),
                new(0f, Wall.V1), new(dw / TileMeters, Wall.V1), new(dw * 0.5f / TileMeters, Wall.V0));
            Tri(new(cx + hw, yEave, zFront - 0.02f), new(cx - hw, yEave, zFront - 0.02f), new(cx, yPeak, zFront - 0.02f),
                new(0f, Window.V1), new(dw / TileMeters, Window.V1), new(dw * 0.5f / TileMeters, Window.V0));
            MarkSolid(first);
            // Dormer ridge cap
            Box(cx, yPeak - 0.06f, (zOut + zPeakEnd) * 0.5f, 0.16f, 0.14f, zOut - zPeakEnd, Accent, Accent);
        }

        /// <summary>
        /// Pitched gable roof with real cut-out attic dormer openings (zero roof plane clipping through dormer glass!),
        /// open timber-raftered hollow attic, eaves, gable triangles, and dark ridge beam.
        /// </summary>
        public void GableRoof(float w, float d, float yWall, float yBase, float ridgeH, float overhang, DormerCut[]? dormers = null)
        {
            float hw = w * 0.5f + overhang;
            float hd = d * 0.5f + overhang;
            float yPeak = yBase + ridgeH;
            float uLen = (hw * 2f) / TileMeters;

            // Helper to sample a point on the front (+Z) roof slope at normalized height t in [0..1]
            Vector3 SlopePt(float x, float t, float yOff = 0f) =>
                new(x, yBase + ridgeH * t + yOff, hd * (1f - t));

            void FrontSlopePatch(float x0, float x1, float t0, float t1)
            {
                if (x1 - x0 < 0.04f || t1 - t0 < 0.02f) return;
                float u0 = (x0 + hw) / TileMeters;
                float u1 = (x1 + hw) / TileMeters;
                float vSpan = Roof.V1 - Roof.V0;
                var sub = new Strip(Roof.V1 - vSpan * t1, Roof.V1 - vSpan * t0);
                RoofSlab(SlopePt(x0, t0), SlopePt(x1, t0), SlopePt(x1, t1), SlopePt(x0, t1), u0, u1, sub);
            }

            if (dormers == null || dormers.Length == 0)
            {
                FrontSlopePatch(-hw, hw, 0f, 1f);
            }
            else
            {
                // Cut real rectangular holes out of the front (+Z) roof slope for every attic dormer!
                const float tBot = 0.24f;
                const float tTop = 0.78f;
                var sorted = dormers.OrderBy(dm => dm.CenterX).ToArray();
                float cursorX = -hw;
                foreach (var dm in sorted)
                {
                    float dx0 = Math.Clamp(dm.CenterX - dm.Width * 0.5f, cursorX + 0.2f, hw - 0.5f);
                    float dx1 = Math.Clamp(dm.CenterX + dm.Width * 0.5f, dx0 + 0.6f, hw - 0.2f);
                    // Full-slope strip to the left of the dormer opening
                    FrontSlopePatch(cursorX, dx0, 0f, 1f);
                    // Lower eave strip below the dormer sill & upper ridge strip above the dormer roof
                    FrontSlopePatch(dx0, dx1, 0f, tBot);
                    FrontSlopePatch(dx0, dx1, tTop, 1f);

                    // Emit the hollow attic dormer protruding cleanly out of the real cut opening!
                    float ySill = yBase + ridgeH * tBot;
                    float zSill = hd * (1f - tBot);
                    float yTop  = yBase + ridgeH * (tTop - 0.08f);
                    EmitDormerInOpening((dx0 + dx1) * 0.5f, dx1 - dx0, ySill, zSill, yTop, ridgeH / hd);
                    cursorX = dx1;
                }
                FrontSlopePatch(cursorX, hw, 0f, 1f);
            }

            RoofSlab(new(hw, yBase, -hd), new(-hw, yBase, -hd), new(-hw, yPeak, 0f), new(hw, yPeak, 0f), 0f, uLen, Roof);
            RoofWalls(w, d, yWall, (_, z) => yPeak - ridgeH * MathF.Abs(z) / hd);

            // Bold timber/iron ridge cap
            Box(0f, yPeak - 0.08f, 0f, hw * 2.04f, 0.24f, 0.30f, Accent, Accent);
        }

        /// <summary>4-sided steep hipped terracotta roof with real cut-out front dormer holes & hollow attic.</summary>
        public void HipRoof(float w, float d, float yWall, float yBase, float ridgeH, float overhang, DormerCut[]? dormers = null)
        {
            float hw = w * 0.5f + overhang;
            float hd = d * 0.5f + overhang;
            float rw = MathF.Max(0.5f, hw - hd * 0.55f);
            float yPeak = yBase + ridgeH;
            float uW = (hw * 2f) / TileMeters, uD = (hd * 2f) / TileMeters;

            // Front (+Z) hip trapezoid: linear interpolation across t in [0..1] from [-hw..hw] at z=+hd to [-rw..rw] at z=0
            Vector3 HipPt(float xFrac, float t, float yOff = 0f)
            {
                float halfSpan = hw + (rw - hw) * t;
                return new(xFrac * halfSpan, yBase + ridgeH * t + yOff, hd * (1f - t));
            }
            Vector3 HipWorldPt(float x, float t, float yOff = 0f) =>
                new(x, yBase + ridgeH * t + yOff, hd * (1f - t));

            void FrontHipPatch(float xL0, float xR0, float xL1, float xR1, float t0, float t1)
            {
                float vSpan = Roof.V1 - Roof.V0;
                var sub = new Strip(Roof.V1 - vSpan * t1, Roof.V1 - vSpan * t0);
                RoofSlab(HipWorldPt(xL0, t0), HipWorldPt(xR0, t0), HipWorldPt(xR1, t1), HipWorldPt(xL1, t1),
                    (xL0 + hw) / TileMeters, (xR0 + hw) / TileMeters, sub);
            }

            if (dormers == null || dormers.Length == 0)
            {
                FrontHipPatch(-hw, hw, -rw, rw, 0f, 1f);
            }
            else
            {
                const float tBot = 0.22f;
                const float tTop = 0.76f;
                float edgeL(float t) => -(hw + (rw - hw) * t);
                float edgeR(float t) =>  (hw + (rw - hw) * t);
                var sorted = dormers.OrderBy(dm => dm.CenterX).ToArray();
                // Lower full-width eave strip below tBot, upper ridge strip above tTop
                FrontHipPatch(edgeL(0f), edgeR(0f), edgeL(tBot), edgeR(tBot), 0f, tBot);
                FrontHipPatch(edgeL(tTop), edgeR(tTop), edgeL(1f), edgeR(1f), tTop, 1f);

                // Middle band [tBot..tTop] pierced around every dormer opening!
                float curL0 = edgeL(tBot), curL1 = edgeL(tTop);
                foreach (var dm in sorted)
                {
                    float dx0 = Math.Clamp(dm.CenterX - dm.Width * 0.5f, MathF.Max(curL0, curL1) + 0.15f, edgeR(tTop) - 0.8f);
                    float dx1 = Math.Clamp(dm.CenterX + dm.Width * 0.5f, dx0 + 0.6f, edgeR(tTop) - 0.15f);
                    FrontHipPatch(curL0, dx0, curL1, dx0, tBot, tTop);
                    float ySill = yBase + ridgeH * tBot;
                    float zSill = hd * (1f - tBot);
                    float yTop  = yBase + ridgeH * (tTop - 0.08f);
                    EmitDormerInOpening((dx0 + dx1) * 0.5f, dx1 - dx0, ySill, zSill, yTop, ridgeH / hd);
                    curL0 = dx1; curL1 = dx1;
                }
                FrontHipPatch(curL0, edgeR(tBot), curL1, edgeR(tTop), tBot, tTop);
            }

            RoofSlab(new(hw, yBase, -hd), new(-hw, yBase, -hd), new(-rw, yPeak, 0f), new(rw, yPeak, 0f), 0f, uW, Roof);
            RoofSlab(new(hw, yBase, hd), new(hw, yBase, -hd), new(rw, yPeak, 0f), new(rw, yPeak, 0f), 0f, uD, Roof);
            RoofSlab(new(-hw, yBase, -hd), new(-hw, yBase, hd), new(-rw, yPeak, 0f), new(-rw, yPeak, 0f), 0f, uD, Roof);
            RoofWalls(w, d, yWall, (x, z) => MathF.Min(
                yPeak - ridgeH * MathF.Abs(z) / hd,
                yBase + ridgeH * (hw - MathF.Abs(x)) / MathF.Max(0.05f, hw - rw)));
            Box(0f, yPeak - 0.06f, 0f, rw * 2.08f, 0.22f, 0.28f, Accent, Accent);
        }

        /// <summary>Quad with per-edge vertex alpha (used by roads & plazas so outer edges feather organically into dirt/mud!).</summary>
        public void QuadFeathered(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float u0, float u1, Strip strip, float alphaAB, float alphaCD, bool flipV = false)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            float len = n.Length();
            if (len < 1e-6f) return;
            n /= len;
            uint s = (uint)Verts.Count;
            float va = flipV ? strip.V0 : strip.V1;
            float vb = flipV ? strip.V1 : strip.V0;
            var uv1 = SlotUV1((strip.V0 + strip.V1) * 0.5f);
            var colAB = new Vector4(1f, 1f, 1f, alphaAB);
            var colCD = new Vector4(1f, 1f, 1f, alphaCD);
            Verts.Add(new Vertex { Position = a, Normal = n, UV = new(u0, va), UV1 = uv1, UV2 = WorldMeterUV2(a, n), Color = colAB });
            Verts.Add(new Vertex { Position = b, Normal = n, UV = new(u1, va), UV1 = uv1, UV2 = WorldMeterUV2(b, n), Color = colAB });
            Verts.Add(new Vertex { Position = c, Normal = n, UV = new(u1, vb), UV1 = uv1, UV2 = WorldMeterUV2(c, n), Color = colCD });
            Verts.Add(new Vertex { Position = d, Normal = n, UV = new(u0, vb), UV1 = uv1, UV2 = WorldMeterUV2(d, n), Color = colCD });
            Indices.Add(s); Indices.Add(s + 1); Indices.Add(s + 2);
            Indices.Add(s); Indices.Add(s + 2); Indices.Add(s + 3);
        }

        /// <summary>Quad with independent per-vertex alpha (for smooth longitudinal + lateral fading of mud/dirt footpaths).</summary>
        public void QuadFeathered4(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float u0, float u1, Strip strip, float alphaA, float alphaB, float alphaC, float alphaD, bool flipV = false)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            float len = n.Length();
            if (len < 1e-6f) return;
            n /= len;
            uint s = (uint)Verts.Count;
            float va = flipV ? strip.V0 : strip.V1;
            float vb = flipV ? strip.V1 : strip.V0;
            var uv1 = SlotUV1((strip.V0 + strip.V1) * 0.5f);
            Verts.Add(new Vertex { Position = a, Normal = n, UV = new(u0, va), UV1 = uv1, UV2 = WorldMeterUV2(a, n), Color = new(1f, 1f, 1f, alphaA) });
            Verts.Add(new Vertex { Position = b, Normal = n, UV = new(u1, va), UV1 = uv1, UV2 = WorldMeterUV2(b, n), Color = new(1f, 1f, 1f, alphaB) });
            Verts.Add(new Vertex { Position = c, Normal = n, UV = new(u1, vb), UV1 = uv1, UV2 = WorldMeterUV2(c, n), Color = new(1f, 1f, 1f, alphaC) });
            Verts.Add(new Vertex { Position = d, Normal = n, UV = new(u0, vb), UV1 = uv1, UV2 = WorldMeterUV2(d, n), Color = new(1f, 1f, 1f, alphaD) });
            Indices.Add(s); Indices.Add(s + 1); Indices.Add(s + 2);
            Indices.Add(s); Indices.Add(s + 2); Indices.Add(s + 3);
        }

        /// <summary>Hanging wrought-iron tavern/apothecary shop sign projecting over the street (left side of reference!).</summary>
        public void HangingShopSign(float x, float y, float zWallOut, Vector3 outNormal)
        {
            Vector3 rightV = Vector3.Cross(Vector3.UnitY, outNormal);
            Vector3 basePt = new(x, y, zWallOut);
            OrientedBox(basePt + outNormal * 0.04f, rightV, outNormal, 0.14f, 0.42f, 0.08f, Accent);
            OrientedBox(basePt + outNormal * 0.55f + Vector3.UnitY * 0.14f, rightV, outNormal, 0.06f, 0.06f, 1.05f, Accent);
            OrientedBox(basePt + outNormal * 0.30f - Vector3.UnitY * 0.06f, rightV, outNormal, 0.05f, 0.05f, 0.62f, Accent);
            OrientedBox(basePt + outNormal * 0.42f + Vector3.UnitY * 0.04f, rightV, outNormal, 0.04f, 0.16f, 0.04f, Accent);
            OrientedBox(basePt + outNormal * 0.86f + Vector3.UnitY * 0.04f, rightV, outNormal, 0.04f, 0.16f, 0.04f, Accent);
            OrientedBox(basePt + outNormal * 0.64f - Vector3.UnitY * 0.28f, rightV, outNormal, 0.08f, 0.52f, 0.68f, Door);
            OrientedBox(basePt + outNormal * 0.64f - Vector3.UnitY * 0.02f, rightV, outNormal, 0.11f, 0.06f, 0.72f, Accent);
            OrientedBox(basePt + outNormal * 0.64f - Vector3.UnitY * 0.54f, rightV, outNormal, 0.11f, 0.06f, 0.72f, Accent);
            // A tankard on both faces
            Vector3 board = basePt + outNormal * 0.64f - Vector3.UnitY * 0.28f;
            OrientedBox(board - outNormal * 0.03f - Vector3.UnitY * 0.03f, rightV, outNormal, 0.13f, 0.24f, 0.19f, Roof);
            OrientedBox(board - outNormal * 0.03f + Vector3.UnitY * 0.115f, rightV, outNormal, 0.14f, 0.06f, 0.22f, Window);
            OrientedBox(board + outNormal * 0.12f - Vector3.UnitY * 0.03f, rightV, outNormal, 0.12f, 0.15f, 0.05f, Roof);
        }

        /// <summary>Stepped stone storybook chimney with terracotta chimney pot.</summary>
        public void SteppedChimney(float cx, float yBase, float cz, float h)
        {
            Box(cx, yBase, cz, 0.96f, h * 0.55f, 0.96f, Foundation, Foundation, collide: true);
            Box(cx, yBase + h * 0.55f, cz, 0.74f, h * 0.45f, 0.74f, Foundation, Cornice, collide: true);
            Box(cx, yBase + h, cz, 0.90f, 0.16f, 0.90f, Cornice, Accent);
            Box(cx, yBase + h + 0.16f, cz, 0.34f, 0.38f, 0.34f, Roof, Accent);
        }

        /// <summary>Highest step of a staircase (m). Well under the step height of a character, so walking up never turns into climbing.</summary>
        private const float HighestStep = 0.20f;
        /// <summary>Free width on each side of a flight of stairs (m), for the shoulders.</summary>
        private const float StairMargin = 0.30f;

        /// <summary>A flight of stairs up along +Z from <see cref="Z0"/>. The floor over it has a hole for it.</summary>
        public readonly record struct Flight(float X, float Z0, float Width, float Run)
        {
            public float Left => X - Width * 0.5f - StairMargin;
            public float Right => X + Width * 0.5f + StairMargin;
            public float Top => Z0 + Run;
        }

        /// <summary>Walkable wooden staircase from <paramref name="yStart"/> to the floor at <paramref name="yEnd"/>.</summary>
        public void InteriorStairs(in Flight flight, float yStart, float yEnd)
        {
            Stairs.Add(new Staircase(new(flight.X, yStart, flight.Z0), new(flight.X, yEnd, flight.Top)));
            int steps = (int)MathF.Ceiling((yEnd - yStart) / HighestStep);
            float dy = (yEnd - yStart) / steps, dz = flight.Run / steps;
            for (int i = 0; i < steps; i++)
                Box(flight.X, yStart + i * dy - (i > 0 ? dy : 0f), flight.Z0 + (i + 0.5f) * dz, flight.Width, i > 0 ? dy * 2f : dy, dz + 0.01f, Door, Door, bottom: true, collide: true);
        }

        /// <summary>Upper floor from wall to wall, with its top at <paramref name="yTop"/>, a hole over the stairs that come up and a railing around it.</summary>
        public void UpperFloor(float w, float d, float wBelow, float yTop, in Flight up)
        {
            const float thick = 0.22f, rail = 0.95f;
            float x0 = -w * 0.5f + 0.01f, x1 = -x0, z0 = -d * 0.5f + 0.01f, z1 = -z0;
            float under = wBelow * 0.5f - WallThick;
            float left = MathF.Max(-under, up.Left), right = MathF.Min(under, up.Right);
            // Nobody stands upright under the floor over the first steps, so the hole begins with the stairs.
            float back = MathF.Max(z0, up.Z0 - 0.1f);
            void Slab(float ax, float bx, float az, float bz)
            {
                if (bx - ax > 0.02f && bz - az > 0.02f)
                    Box((ax + bx) * 0.5f, yTop - thick, (az + bz) * 0.5f, bx - ax, thick, bz - az, Belt, Door, bottom: true, collide: true);
            }
            Slab(x0, left, z0, z1);
            Slab(right, x1, z0, z1);
            Slab(left, right, z0, back);
            Slab(left, right, up.Top, z1);

            void Rail(float ax, float bx, float az, float bz)
            {
                float cx = (ax + bx) * 0.5f, cz = (az + bz) * 0.5f, lx = bx - ax, lz = bz - az;
                Box(cx, yTop + rail - 0.08f, cz, lx + 0.08f, 0.08f, lz + 0.08f, Belt, Belt, bottom: true);
                int posts = Math.Max(2, (int)(MathF.Max(lx, lz) / 0.32f) + 1);
                for (int i = 0; i < posts; i++)
                {
                    float t = (float)i / (posts - 1);
                    Box(ax + lx * t, yTop, az + lz * t, 0.06f, rail - 0.08f, 0.06f, Belt);
                }
                Colliders.Add(new ColliderBox(new(cx, yTop + rail * 0.5f, cz), new(lx + 0.08f, rail, lz + 0.08f)));
            }
            if (x1 - WallThick - right > 0.6f) Rail(right + 0.04f, right + 0.04f, back, up.Top);
            if (left - x0 - WallThick > 0.6f) Rail(left - 0.04f, left - 0.04f, back, up.Top);
            if (back - z0 - WallThick > 0.2f) Rail(left, right, back - 0.04f, back - 0.04f);
        }
    }

    /// <summary>Builds a complete hollow enterable storybook building or street prop with exact compound colliders and real door/window openings.</summary>
    public static BuildingSpec BuildBuilding(BuildingArchetype archetype)
    {
        var acc = new MeshAcc();

        switch (archetype)
        {
            case BuildingArchetype.CottageSmall:
            {
                float w = 6.4f, d = 5.4f;
                // Solid stone foundation strictly below FloorY (anchors on curved hills, never fills the room!)
                acc.Box(0f, -3.0f, 0f, w + 0.26f, 3.0f + FloorY, d + 0.26f, Foundation, Door, collide: true);
                acc.HollowStory(w, d, FloorY, 2.95f,
                    front: new[]
                    {
                        new Opening(-1.25f, FloorY, 1.32f, 2.28f, IsDoor: true, Arched: true),
                        new Opening( 1.20f, FloorY + 0.85f, 1.35f, 1.48f, IsDoor: false, Arched: true)
                    },
                    back: new[] { new Opening(0f, FloorY + 0.90f, 1.30f, 1.35f, IsDoor: false, Arched: false) },
                    right: new[] { new Opening(0f, FloorY + 0.90f, 1.25f, 1.35f, IsDoor: false, Arched: true) },
                    left: new[] { new Opening(0f, FloorY + 0.90f, 1.20f, 1.35f, IsDoor: false, Arched: false) });
                acc.ArchedPorchHood(-1.25f, FloorY + 2.65f, d * 0.5f, 1.95f, 0.75f);
                acc.Box(0f, FloorY + 2.92f, 0f, w + 0.38f, 0.24f, d + 0.38f, Cornice, Cornice);
                acc.GableRoof(w, d, 2.95f + FloorY, FloorY + 3.12f, 2.55f, 0.52f, new[] { new MeshAcc.DormerCut(1.15f, 1.50f) });
                acc.SteppedChimney(w * 0.30f, FloorY + 3.70f, -d * 0.16f, 2.55f);
                break;
            }
            case BuildingArchetype.CottageLong:
            {
                // Hero Old-World storybook inn/apothecary inspired directly by the user's reference picture:
                // arched plank door + hanging iron sign on left, arched parlor window under timber porch hood center,
                // half-timbered bay window on right, dormers & chimney!
                float w = 9.4f, d = 6.2f;
                acc.Box(0f, -3.0f, 0f, w + 0.28f, 3.0f + FloorY, d + 0.28f, Foundation, Door, collide: true);
                acc.HollowStory(w, d, FloorY, 3.15f,
                    front: new[]
                    {
                        new Opening(-2.85f, FloorY, 1.34f, 2.34f, IsDoor: true, Arched: true),
                        new Opening(-0.20f, FloorY + 0.78f, 1.48f, 1.68f, IsDoor: false, Arched: true),
                        new Opening( 2.70f, FloorY + 0.70f, 1.95f, 1.60f, IsDoor: false, Arched: false)
                    },
                    back: new[]
                    {
                        new Opening(-2.1f, FloorY + 0.85f, 1.35f, 1.45f, IsDoor: false, Arched: false),
                        new Opening( 2.1f, FloorY + 0.85f, 1.35f, 1.45f, IsDoor: false, Arched: false)
                    },
                    right: new[] { new Opening(0f, FloorY + 0.90f, 1.40f, 1.45f, IsDoor: false, Arched: true) },
                    left: new[] { new Opening(0f, FloorY + 0.90f, 1.30f, 1.40f, IsDoor: false, Arched: true) });

                // Storybook facade details: hanging iron sign, arched hood, timber bay window on the ground floor
                acc.HangingShopSign(-3.85f, FloorY + 2.68f, d * 0.5f, Vector3.UnitZ);
                acc.ArchedPorchHood(-0.20f, FloorY + 2.86f, d * 0.5f, 2.35f, 0.82f);
                acc.BayWindowOriel(2.70f, FloorY + 0.10f, d * 0.5f, 2.45f, 2.20f, 0.78f);

                // Jettied eaves + steep terracotta gable roof + dormer + crooked chimney
                acc.CorbelRow(w, d, FloorY + 3.15f, 6, 4);
                acc.Box(0f, FloorY + 3.15f, 0f, w + 0.44f, 0.26f, d + 0.44f, Cornice, Cornice);
                acc.GableRoof(w, d, 3.15f + FloorY, FloorY + 3.38f, 3.05f, 0.58f, new[] { new MeshAcc.DormerCut(-1.60f, 1.65f), new MeshAcc.DormerCut(2.20f, 1.65f) });
                acc.SteppedChimney(-w * 0.36f, FloorY + 4.10f, -d * 0.14f, 2.75f);
                break;
            }
            case BuildingArchetype.TownhouseNarrow:
            {
                // 2-story jettied Prague/Rothenburg townhouse with cantilevered upper floor, oriel & interior stairs!
                float w1 = 6.2f, d1 = 7.0f;
                float w2 = 6.9f, d2 = 7.7f; // cantilevered +0.35 m overhang on every side!
                float h1 = 3.10f, h2 = 2.95f;
                acc.Box(0f, -3.0f, 0f, w1 + 0.26f, 3.0f + FloorY, d1 + 0.26f, Foundation, Door, collide: true);
                var stairs = new MeshAcc.Flight(-w1 * 0.5f + 0.90f, -d1 * 0.5f + 0.8f, 1.15f, 4.2f);
                acc.HollowStory(w1, d1, FloorY, h1, stairs: stairs,
                    front: new[]
                    {
                        new Opening(-1.25f, FloorY, 1.34f, 2.34f, IsDoor: true, Arched: true),
                        new Opening( 1.25f, FloorY + 0.72f, 1.55f, 1.65f, IsDoor: false, Arched: true)
                    },
                    back: new[] { new Opening(0f, FloorY + 0.85f, 1.45f, 1.50f, IsDoor: false, Arched: false) },
                    right: new[] { new Opening(0.6f, FloorY + 0.90f, 1.35f, 1.45f, IsDoor: false, Arched: false) },
                    left: new[] { new Opening(-0.6f, FloorY + 0.90f, 1.35f, 1.45f, IsDoor: false, Arched: false) });

                // Second floor slab (leaves stairwell cutout along left rear!) + interior wooden stairs
                float y2 = FloorY + h1;
                acc.CorbelRow(w1, d1, y2, 4, 4);
                acc.UpperFloor(w2, d2, w1, y2 + 0.08f, stairs);
                acc.InteriorStairs(stairs, FloorY, y2 + 0.08f);

                acc.HollowStory(w2, d2, y2 + 0.08f, h2,
                    front: new[]
                    {
                        new Opening(-1.95f, y2 + 0.85f, 1.15f, 1.50f, IsDoor: false, Arched: true),
                        new Opening( 1.95f, y2 + 0.85f, 1.15f, 1.50f, IsDoor: false, Arched: true)
                    },
                    back: new[] { new Opening(0f, y2 + 0.90f, 1.45f, 1.45f, IsDoor: false, Arched: false) },
                    right: new[] { new Opening(0f, y2 + 0.90f, 1.35f, 1.45f, IsDoor: false, Arched: true) },
                    left: new[] { new Opening(0f, y2 + 0.90f, 1.35f, 1.45f, IsDoor: false, Arched: false) });

                acc.BayWindowOriel(0f, y2 + 0.12f, d2 * 0.5f, 2.05f, 2.15f, 0.72f);
                acc.Box(0f, y2 + h2 + 0.06f, 0f, w2 + 0.42f, 0.28f, d2 + 0.42f, Cornice, Cornice);
                acc.GableRoof(w2, d2, y2 + 0.08f + h2, y2 + h2 + 0.30f, 2.85f, 0.50f);
                acc.SteppedChimney(w2 * 0.28f, y2 + h2 + 0.80f, -d2 * 0.15f, 2.65f);
                break;
            }
            case BuildingArchetype.ShopCorner:
            {
                // Grand corner tavern/apothecary with 2 street entrances, hanging signs, projecting corner turret & steep hipped roof!
                float w1 = 8.0f, d1 = 8.0f;
                float w2 = 8.7f, d2 = 8.7f;
                float h1 = 3.25f, h2 = 3.05f;
                acc.Box(0f, -3.0f, 0f, w1 + 0.28f, 3.0f + FloorY, d1 + 0.28f, Foundation, Door, collide: true);
                var stairs = new MeshAcc.Flight(-w1 * 0.5f + 0.95f, -d1 * 0.5f + 0.9f, 1.20f, 4.5f);
                acc.HollowStory(w1, d1, FloorY, h1, stairs: stairs,
                    front: new[]
                    {
                        new Opening(-1.95f, FloorY, 1.32f, 2.38f, IsDoor: true, Arched: true),
                        new Opening( 1.45f, FloorY + 0.65f, 2.10f, 1.85f, IsDoor: false, Arched: true)
                    },
                    back: new[] { new Opening(0f, FloorY + 0.85f, 1.50f, 1.50f, IsDoor: false, Arched: false) },
                    right: new[]
                    {
                        new Opening(-1.55f, FloorY + 0.70f, 1.80f, 1.75f, IsDoor: false, Arched: true),
                        new Opening( 1.75f, FloorY, 1.32f, 2.34f, IsDoor: true, Arched: true)
                    },
                    left: new[] { new Opening(0f, FloorY + 0.85f, 1.50f, 1.50f, IsDoor: false, Arched: true) });

                acc.ArchedPorchHood(1.45f, FloorY + 2.88f, d1 * 0.5f, 2.75f, 0.85f);
                acc.HangingShopSign(-3.20f, FloorY + 2.75f, d1 * 0.5f, Vector3.UnitZ);
                acc.HangingShopSign(w1 * 0.5f, FloorY + 2.75f, 3.10f, Vector3.UnitX);
                // Solid stone side-entrance landing terrace + wide descending step outside the +X side door
                // (anchors deep into ground below so stepping out never drops off an embankment!)
                acc.Box(w1 * 0.5f + 0.72f, -1.6f, -1.75f, 1.48f, 1.6f + FloorY - 0.02f, 2.15f, Foundation, Foundation, collide: true);
                acc.Box(w1 * 0.5f + 1.56f, -1.6f, -1.75f, 0.42f, 1.6f + FloorY * 0.52f, 2.15f, Foundation, Foundation, collide: true);

                float y2 = FloorY + h1;
                acc.CorbelRow(w1, d1, y2, 5, 5);
                acc.UpperFloor(w2, d2, w1, y2 + 0.08f, stairs);
                acc.InteriorStairs(stairs, FloorY, y2 + 0.08f);

                acc.HollowStory(w2, d2, y2 + 0.08f, h2,
                    front: new[]
                    {
                        new Opening(-1.90f, y2 + 0.85f, 1.45f, 1.60f, IsDoor: false, Arched: true),
                        new Opening( 1.90f, y2 + 0.85f, 1.45f, 1.60f, IsDoor: false, Arched: true)
                    },
                    back: new[]
                    {
                        new Opening(-1.80f, y2 + 0.90f, 1.35f, 1.45f, IsDoor: false, Arched: false),
                        new Opening( 1.80f, y2 + 0.90f, 1.35f, 1.45f, IsDoor: false, Arched: false)
                    },
                    right: new[]
                    {
                        new Opening(-1.80f, y2 + 0.85f, 1.45f, 1.60f, IsDoor: false, Arched: true),
                        new Opening( 1.80f, y2 + 0.85f, 1.45f, 1.60f, IsDoor: false, Arched: true)
                    },
                    left: new[] { new Opening(0f, y2 + 0.85f, 1.50f, 1.55f, IsDoor: false, Arched: true) });

                // Signature storybook corner turret perched on the front-right corner!
                float tx = w2 * 0.5f - 0.15f, tz = d2 * 0.5f - 0.15f;
                acc.CornerTurret(w2 * 0.5f, d2 * 0.5f, tx, tz, 2.20f, y2 - 0.25f, h2 + 0.75f, w1 * 0.5f, d1 * 0.5f);
                acc.ConicalTurret(tx, y2 + h2 + 0.46f, tz, 1.78f, 3.55f);

                acc.Box(0f, y2 + h2 + 0.06f, 0f, w2 + 0.48f, 0.30f, d2 + 0.48f, Cornice, Cornice);
                acc.HipRoof(w2, d2, y2 + 0.08f + h2, y2 + h2 + 0.34f, 2.95f, 0.56f, new[] { new MeshAcc.DormerCut(-1.55f, 1.65f) });
                acc.SteppedChimney(-w2 * 0.28f, y2 + h2 + 1.00f, -d2 * 0.22f, 2.80f);
                break;
            }
            case BuildingArchetype.Warehouse:
            {
                // Tall enterable timber-framed guildhall / carriage house with wide arched doorway & upper clerestory glass!
                float w = 11.4f, d = 7.8f, h = 4.45f;
                acc.Box(0f, -3.0f, 0f, w + 0.30f, 3.0f + FloorY, d + 0.30f, Foundation, Door, collide: true);
                acc.HollowStory(w, d, FloorY, h,
                    front: new[]
                    {
                        new Opening(-3.45f, FloorY + 1.25f, 1.55f, 1.65f, IsDoor: false, Arched: true),
                        new Opening( 0.00f, FloorY,         2.10f, 2.85f, IsDoor: true,  Arched: true),
                        new Opening( 3.45f, FloorY + 1.25f, 1.55f, 1.65f, IsDoor: false, Arched: true)
                    },
                    back: new[]
                    {
                        new Opening(-2.60f, FloorY + 1.25f, 1.50f, 1.55f, IsDoor: false, Arched: false),
                        new Opening( 2.60f, FloorY + 1.25f, 1.50f, 1.55f, IsDoor: false, Arched: false)
                    },
                    right: new[]
                    {
                        new Opening(-1.55f, FloorY + 1.25f, 1.45f, 1.55f, IsDoor: false, Arched: true),
                        new Opening( 1.55f, FloorY + 1.25f, 1.45f, 1.55f, IsDoor: false, Arched: true)
                    },
                    left: new[]
                    {
                        new Opening(-1.55f, FloorY + 1.25f, 1.45f, 1.55f, IsDoor: false, Arched: true),
                        new Opening( 1.55f, FloorY + 1.25f, 1.45f, 1.55f, IsDoor: false, Arched: true)
                    });
                acc.ArchedPorchHood(0f, FloorY + 3.25f, d * 0.5f, 2.95f, 0.90f);
                acc.CorbelRow(w, d, FloorY + h, 7, 5);
                acc.Box(0f, FloorY + h - 0.04f, 0f, w + 0.46f, 0.30f, d + 0.46f, Cornice, Cornice);
                acc.GableRoof(w, d, FloorY + h, FloorY + h + 0.24f, 3.05f, 0.56f, new[] { new MeshAcc.DormerCut(-2.4f, 1.65f), new MeshAcc.DormerCut(2.4f, 1.65f) });
                break;
            }
            case BuildingArchetype.CityMidrise:
            {
                // Grand 3-story Old-World burgher residence (warm jettied timber/stucco + oriel + steep terracotta hip roof & dormers!)
                float w1 = 9.4f, d1 = 8.6f;
                float w2 = 10.1f, d2 = 9.3f;
                float h1 = 3.25f, h2 = 3.00f, h3 = 2.90f;
                acc.Box(0f, -3.0f, 0f, w1 + 0.30f, 3.0f + FloorY, d1 + 0.30f, Foundation, Door, collide: true);
                var stairs = new MeshAcc.Flight(-w1 * 0.5f + 1.00f, -d1 * 0.5f + 0.9f, 1.25f, 4.6f);
                var topStairs = new MeshAcc.Flight(w1 * 0.5f - 0.85f, -d1 * 0.5f + 0.9f, 1.25f, 4.4f);
                acc.HollowStory(w1, d1, FloorY, h1, stairs: stairs,
                    front: new[]
                    {
                        new Opening(-2.55f, FloorY + 0.68f, 1.80f, 1.80f, IsDoor: false, Arched: true),
                        new Opening( 0.00f, FloorY,         1.40f, 2.42f, IsDoor: true,  Arched: true),
                        new Opening( 2.55f, FloorY + 0.68f, 1.80f, 1.80f, IsDoor: false, Arched: true)
                    },
                    back: new[]
                    {
                        new Opening(-2.2f, FloorY + 0.85f, 1.50f, 1.55f, IsDoor: false, Arched: false),
                        new Opening( 2.2f, FloorY + 0.85f, 1.50f, 1.55f, IsDoor: false, Arched: false)
                    },
                    right: new[]
                    {
                        new Opening(-1.8f, FloorY + 0.85f, 1.50f, 1.60f, IsDoor: false, Arched: true),
                        new Opening( 1.8f, FloorY + 0.85f, 1.50f, 1.60f, IsDoor: false, Arched: true)
                    },
                    left: new[]
                    {
                        new Opening(-1.8f, FloorY + 0.85f, 1.50f, 1.60f, IsDoor: false, Arched: true),
                        new Opening( 1.8f, FloorY + 0.85f, 1.50f, 1.60f, IsDoor: false, Arched: true)
                    });
                acc.ArchedPorchHood(0f, FloorY + 2.88f, d1 * 0.5f, 2.35f, 0.85f);

                float y2 = FloorY + h1;
                acc.CorbelRow(w1, d1, y2, 6, 5);
                acc.UpperFloor(w2, d2, w1, y2 + 0.08f, stairs);
                acc.InteriorStairs(stairs, FloorY, y2 + 0.08f);

                acc.HollowStory(w2, d2, y2 + 0.08f, h2, stairs: topStairs,
                    front: new[]
                    {
                        new Opening(-2.80f, y2 + 0.85f, 1.50f, 1.62f, IsDoor: false, Arched: true),
                        new Opening( 0.00f, y2 + 0.85f, 1.65f, 1.65f, IsDoor: false, Arched: true),
                        new Opening( 2.80f, y2 + 0.85f, 1.50f, 1.62f, IsDoor: false, Arched: true)
                    },
                    back: new[]
                    {
                        new Opening(-2.4f, y2 + 0.90f, 1.45f, 1.50f, IsDoor: false, Arched: false),
                        new Opening( 2.4f, y2 + 0.90f, 1.45f, 1.50f, IsDoor: false, Arched: false)
                    },
                    right: new[]
                    {
                        new Opening(-2.0f, y2 + 0.85f, 1.45f, 1.55f, IsDoor: false, Arched: true),
                        new Opening( 2.0f, y2 + 0.85f, 1.45f, 1.55f, IsDoor: false, Arched: true)
                    },
                    left: new[]
                    {
                        new Opening(-2.0f, y2 + 0.85f, 1.45f, 1.55f, IsDoor: false, Arched: true),
                        new Opening( 2.0f, y2 + 0.85f, 1.45f, 1.55f, IsDoor: false, Arched: true)
                    });

                float y3 = y2 + 0.08f + h2;
                acc.UpperFloor(w2, d2, w2, y3 + 0.10f, topStairs);
                acc.InteriorStairs(topStairs, y2 + 0.08f, y3 + 0.10f);
                acc.HollowStory(w2, d2, y3 + 0.10f, h3,
                    front: new[]
                    {
                        new Opening(-2.80f, y3 + 0.82f, 1.45f, 1.55f, IsDoor: false, Arched: true),
                        new Opening( 2.80f, y3 + 0.82f, 1.45f, 1.55f, IsDoor: false, Arched: true)
                    },
                    back: new[] { new Opening(0f, y3 + 0.85f, 1.55f, 1.50f, IsDoor: false, Arched: false) },
                    right: new[] { new Opening(0f, y3 + 0.85f, 1.50f, 1.50f, IsDoor: false, Arched: true) },
                    left: new[] { new Opening(0f, y3 + 0.85f, 1.50f, 1.50f, IsDoor: false, Arched: true) });

                acc.BayWindowOriel(0f, y3 + 0.14f, d2 * 0.5f, 2.55f, 2.15f, 0.78f);
                acc.Box(0f, y3 + h3 + 0.08f, 0f, w2 + 0.52f, 0.34f, d2 + 0.52f, Cornice, Cornice);
                acc.HipRoof(w2, d2, y3 + 0.10f + h3, y3 + h3 + 0.40f, 3.25f, 0.60f, new[] { new MeshAcc.DormerCut(-2.25f, 1.60f), new MeshAcc.DormerCut(2.25f, 1.60f) });
                acc.SteppedChimney(-w2 * 0.30f, y3 + h3 + 1.15f, -d2 * 0.18f, 2.95f);
                break;
            }
            case BuildingArchetype.StreetLamp:
            {
                acc.Box(0f, -1.0f, 0f, 0.46f, 1.52f, 0.46f, Foundation, Accent, collide: true);
                acc.Box(0f, 0.52f, 0f, 0.16f, 3.70f, 0.16f, Accent, Accent, collide: true);
                acc.Box(0f, 4.08f, 0.48f, 0.12f, 0.12f, 1.05f, Accent, Accent);
                acc.Box(0f, 3.54f, 0.88f, 0.36f, 0.54f, 0.36f, Accent, Accent, new Vector4(1.0f, 0.92f, 0.68f, 1f));
                acc.Box(0f, 4.08f, 0.88f, 0.52f, 0.14f, 0.52f, Accent, Accent);
                break;
            }
            case BuildingArchetype.MarketStall:
            {
                acc.Box(0f, -0.8f, 0f, 3.1f, 1.72f, 1.45f, Door, Door, collide: true);
                acc.Box(-1.42f, 0.92f,  0.62f, 0.12f, 1.70f, 0.12f, Belt, Belt);
                acc.Box( 1.42f, 0.92f,  0.62f, 0.12f, 1.70f, 0.12f, Belt, Belt);
                acc.Box(-1.42f, 0.92f, -0.62f, 0.12f, 1.95f, 0.12f, Belt, Belt);
                acc.Box( 1.42f, 0.92f, -0.62f, 0.12f, 1.95f, 0.12f, Belt, Belt);
                acc.Quad(new(-1.68f, 2.55f, 0.92f), new(1.68f, 2.55f, 0.92f), new(1.68f, 2.95f, -0.85f), new(-1.68f, 2.95f, -0.85f), 0f, 1.2f, Roof);
                break;
            }
            case BuildingArchetype.StoneWell:
            {
                acc.Box(0f, -1.0f, 0f, 2.1f, 2.02f, 2.1f, Foundation, Foundation, collide: true);
                acc.Box(-0.88f, 1.02f, 0f, 0.16f, 1.70f, 0.16f, Belt, Belt);
                acc.Box( 0.88f, 1.02f, 0f, 0.16f, 1.70f, 0.16f, Belt, Belt);
                acc.GableRoof(2.2f, 1.9f, 2.66f, 2.66f, 0.92f, 0.28f);
                break;
            }
        }

        return new BuildingSpec(
            acc.Verts.ToArray(),
            acc.Indices.ToArray(),
            acc.Colliders.ToArray(),
            acc.Doors.ToArray(),
            acc.Windows.ToArray(),
            acc.Solid.ToArray(),
            acc.Stairs.ToArray());
    }

    /// <summary>
    /// Builds a real hinged vertical-plank oak door pivoted at its left jamb (<c>x = 0, y = 0, z = 0</c>), extending along
    /// <c>+X (0..width)</c> and <c>+Y (0..height)</c>, with front &amp; back wrought-iron strap hinges and ring handles.
    /// </summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildDoorMesh(float width, float height, float thickness, bool arched)
    {
        var acc = new MeshAcc();
        float w = MathF.Max(0.75f, width);
        float h = MathF.Max(1.8f, height);
        float t = MathF.Max(0.06f, thickness);

        // Oak plank leaf pivoted at x=0. It fills its square frame; an arch over it is only trim.
        acc.Box(w * 0.5f, 0.01f, 0f, w - 0.02f, h - 0.02f, t, Door, Belt, bottom: true);
        if (arched)
            foreach (float z in new[] { t * 0.5f + 0.012f, -t * 0.5f - 0.012f })
                acc.Box(w * 0.5f, h * 0.90f, z, w * 0.72f, 0.07f, 0.024f, Belt, Belt, bottom: true);

        // Front & back black wrought-iron strap hinges + iron ring handle!
        float zF = t * 0.5f + 0.015f, zB = -t * 0.5f - 0.015f;
        acc.Box(w * 0.26f, h * 0.24f, zF, w * 0.50f, 0.09f, 0.03f, Accent, Accent);
        acc.Box(w * 0.26f, h * 0.74f, zF, w * 0.50f, 0.09f, 0.03f, Accent, Accent);
        acc.Box(w * 0.26f, h * 0.24f, zB, w * 0.50f, 0.09f, 0.03f, Accent, Accent);
        acc.Box(w * 0.26f, h * 0.74f, zB, w * 0.50f, 0.09f, 0.03f, Accent, Accent);
        // Handle plate & pull ring near right edge (both sides so you can open from inside too!)
        acc.Box(w * 0.84f, h * 0.47f, zF + 0.02f, 0.10f, 0.22f, 0.06f, Accent, Accent);
        acc.Box(w * 0.84f, h * 0.47f, zB - 0.02f, 0.10f, 0.22f, 0.06f, Accent, Accent);

        return (acc.Verts.ToArray(), acc.Indices.ToArray());
    }

    /// <summary>
    /// Builds a double-sided refractive glass pane centered at origin (<c>UV1.x = 0</c>) for <c>GlassPass</c>
    /// (<see cref="Asswipe.Shared.Components.Graphics.SurfaceMaterial.Glass"/>).
    /// </summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildGlassPaneMesh(float width, float height, float thickness)
    {
        float hw = MathF.Max(0.2f, width) * 0.5f;
        float hh = MathF.Max(0.2f, height) * 0.5f;
        float ht = MathF.Max(0.015f, thickness) * 0.5f;
        var acc = new MeshAcc { IsGlass = true };
        // Front (+Z) & Back (-Z) glass faces (GlassPass checks gl_FrontFacing for IOR sign!)
        acc.Quad(new(-hw, -hh,  ht), new( hw, -hh,  ht), new( hw,  hh,  ht), new(-hw,  hh,  ht), 0f, 1f, new Strip(0f, 1f));
        acc.Quad(new( hw, -hh, -ht), new(-hw, -hh, -ht), new(-hw,  hh, -ht), new( hw,  hh, -ht), 0f, 1f, new Strip(0f, 1f));
        // Thin edge rims
        acc.Quad(new( hw, -hh,  ht), new( hw, -hh, -ht), new( hw,  hh, -ht), new( hw,  hh,  ht), 0f, 0.1f, new Strip(0f, 1f));
        acc.Quad(new(-hw, -hh, -ht), new(-hw, -hh,  ht), new(-hw,  hh,  ht), new(-hw,  hh, -ht), 0f, 0.1f, new Strip(0f, 1f));
        acc.Quad(new(-hw,  hh,  ht), new( hw,  hh,  ht), new( hw,  hh, -ht), new(-hw,  hh, -ht), 0f, 1f, new Strip(0f, 0.1f));
        acc.Quad(new(-hw, -hh, -ht), new( hw, -hh, -ht), new( hw, -hh,  ht), new(-hw, -hh,  ht), 0f, 1f, new Strip(0f, 0.1f));
        return (acc.Verts.ToArray(), acc.Indices.ToArray());
    }

    /// <summary>Sharp double-sided glass shard mesh spawned when a breakable window shatters.</summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildGlassShardMesh()
    {
        var acc = new MeshAcc { IsGlass = true };
        Vector3 a = new(-0.14f, -0.09f, 0.012f), b = new(0.16f, -0.04f, 0.012f), c = new(0.02f, 0.18f, 0.012f);
        Vector3 a2 = new(-0.14f, -0.09f, -0.012f), b2 = new(0.16f, -0.04f, -0.012f), c2 = new(0.02f, 0.18f, -0.012f);
        acc.Tri(a, b, c, new(0f, 0f), new(1f, 0f), new(0.5f, 1f));
        acc.Tri(b2, a2, c2, new(1f, 0f), new(0f, 0f), new(0.5f, 1f));
        return (acc.Verts.ToArray(), acc.Indices.ToArray());
    }

    // ---------------------------------------------------------------------------------------------------------
    // Conforming Spherical Road Ribbons & Intersection Hubs
    // ---------------------------------------------------------------------------------------------------------

    public readonly record struct RoadStation(Vector3 Position, Vector3 Up, Vector3 Right, float DistanceMeters);

    /// <summary>
    /// Builds a terrain-conforming road ribbon with crowned paved deck + hub-trimmed curbs/sidewalks (zero intersection
    /// clipping!), OR a sunken, organically meandering mud/dirt trough with raised pushed-aside earthen shoulder berms!
    /// </summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildRoadRibbon(
        IReadOnlyList<RoadStation> stations,
        float width,
        RoadSurfaceKind surface,
        bool isAlley = false,
        float startHubRadius = 0f,
        float endHubRadius = 0f,
        int pathSeed = 0,
        Func<Vector3, Vector3>? snapToGround = null,
        Func<Vector3, bool>? suppressSidewalkAt = null)
    {
        if (stations.Count < 2) return (Array.Empty<Vertex>(), Array.Empty<uint>());
        var acc = new MeshAcc { IsRoad = true };
        Vector3 HugGround(Vector3 p, Vector3 up, float clearance) =>
            snapToGround != null ? snapToGround(p) + up * clearance : p + up * clearance;
        Vector3 ConformPaved(Vector3 p, Vector3 up, float minClearance, float maxClearance = 0.42f)
        {
            if (snapToGround == null) return p;
            Vector3 g = snapToGround(p);
            float over = Vector3.Dot(p - g, up);
            if (over < minClearance) return p + up * (minClearance - over);
            if (over > maxClearance) return p - up * (over - maxClearance);
            return p;
        }
        Vector3 BurySkirt(Vector3 p, Vector3 up, float drop) =>
            snapToGround != null ? snapToGround(p) - up * drop : p - up * drop;
        var roadStrip = surface switch
        {
            RoadSurfaceKind.Asphalt => RoadAsphalt,
            RoadSurfaceKind.Cobble => RoadCobble,
            RoadSurfaceKind.Mud => RoadMud,
            _ => RoadDirt
        };
        bool paved = !isAlley && surface is RoadSurfaceKind.Cobble or RoadSurfaceKind.Asphalt;
        bool isMudOrDirt = surface is RoadSurfaceKind.Mud or RoadSurfaceKind.Dirt;
        float baseHalf = MathF.Max(0.65f, width * 0.5f);
        float sidewalkW = paved ? 1.25f : 0f;
        float skirtW = isAlley ? 0.58f : 0.95f;
        float crownH = paved ? 0.195f : (isAlley ? 0.08f : 0.14f);
        float edgeH = paved ? 0.155f : (isAlley ? 0.04f : 0.08f);
        float swH = 0.245f;
        float totalLen = stations[^1].DistanceMeters;

        // Smoothly tuck road deck just below hub deck height inside the hub overlap apron so zero Z-fighting or step occurs!
        float HubApronDrop(float dist)
        {
            float drop = 0f;
            if (startHubRadius > 0.1f && dist < startHubRadius * 1.05f)
            {
                float t = 1f - Math.Clamp((dist - startHubRadius * 0.78f) / MathF.Max(0.1f, startHubRadius * 0.27f), 0f, 1f);
                drop = MathF.Max(drop, t * 0.022f);
            }
            float fromEnd = totalLen - dist;
            if (endHubRadius > 0.1f && fromEnd < endHubRadius * 1.05f)
            {
                float t = 1f - Math.Clamp((fromEnd - endHubRadius * 0.78f) / MathF.Max(0.1f, endHubRadius * 0.27f), 0f, 1f);
                drop = MathF.Max(drop, t * 0.022f);
            }
            return drop;
        }

        // Independent multi-harmonic edge wobble for organic mud/dirt paths (breaks straight printed-carpet borders!)
        float PhaseL = pathSeed * 1.73f + 0.4f;
        float PhaseR = pathSeed * 2.91f + 2.3f;
        float OrganicHalf(float dist, float phase)
        {
            float amp = isAlley ? 0.26f : 0.36f;
            float w = baseHalf
                    + MathF.Sin(dist * 0.72f + phase) * (amp * 0.62f)
                    + MathF.Sin(dist * 1.68f + phase * 1.9f) * (amp * 0.35f)
                    + MathF.Sin(dist * 3.15f + phase * 0.7f) * (amp * 0.18f);
            return MathF.Max(baseHalf * 0.55f, w);
        }

        // Insert exact split stations at hub rims so sidewalks and road aprons align cleanly & symmetrically at every junction!
        var workStations = new List<RoadStation>(stations.Count + 4);
        var splitDists = new List<float>(4);
        if (startHubRadius > 0.1f)
        {
            splitDists.Add(startHubRadius * 0.68f);
            splitDists.Add(startHubRadius + 0.05f);
        }
        if (endHubRadius > 0.1f)
        {
            splitDists.Add(totalLen - endHubRadius - 0.05f);
            splitDists.Add(totalLen - endHubRadius * 0.68f);
        }
        splitDists.Sort();

        for (int i = 0; i < stations.Count; i++)
        {
            var cur = stations[i];
            if (i > 0)
            {
                var prev = stations[i - 1];
                float span = cur.DistanceMeters - prev.DistanceMeters;
                if (span > 0.08f)
                {
                    for (int si = 0; si < splitDists.Count; si++)
                    {
                        float sd = splitDists[si];
                        if (sd <= prev.DistanceMeters + 0.05f || sd >= cur.DistanceMeters - 0.05f) continue;
                        float t = (sd - prev.DistanceMeters) / span;
                        var pos = Vector3.Lerp(prev.Position, cur.Position, t);
                        var up = Vector3.Normalize(Vector3.Lerp(prev.Up, cur.Up, t));
                        var right = Vector3.Normalize(Vector3.Lerp(prev.Right, cur.Right, t));
                        workStations.Add(new RoadStation(pos, up, right, sd));
                    }
                }
            }
            workStations.Add(cur);
        }

        // Precompute per-segment sidewalk emission so every sidewalk start/end gets an intentional beveled stone cutoff cap!
        int segCount = workStations.Count - 1;
        var emitSeg = new bool[segCount];
        var emitLeftArr = new bool[segCount];
        var emitRightArr = new bool[segCount];
        for (int i = 0; i < segCount; i++)
        {
            var a = workStations[i];
            var b = workStations[i + 1];
            if (startHubRadius > 0.1f && b.DistanceMeters < startHubRadius * 0.64f) continue;
            if (endHubRadius > 0.1f && a.DistanceMeters > totalLen - endHubRadius * 0.64f) continue;
            emitSeg[i] = true;
            if (!paved) continue;
            float dMid = (a.DistanceMeters + b.DistanceMeters) * 0.5f;
            bool outsideHubs = (startHubRadius <= 0.1f || dMid >= startHubRadius + 0.02f)
                && (endHubRadius <= 0.1f || dMid <= totalLen - endHubRadius - 0.02f);
            if (!outsideHubs) continue;
            Vector3 midPos = (a.Position + b.Position) * 0.5f;
            Vector3 midRight = Vector3.Normalize(a.Right + b.Right);
            float midW = baseHalf + MathF.Sin(dMid * 0.23f + 0.7f + PhaseL) * 0.26f;
            emitLeftArr[i] = suppressSidewalkAt == null || !suppressSidewalkAt(midPos - midRight * (midW + 1.2f));
            emitRightArr[i] = suppressSidewalkAt == null || !suppressSidewalkAt(midPos + midRight * (midW + 1.2f));
        }

        // Emits an intentional 0.55 m beveled granite cutoff cap (drop-curb ramp + cheek faces + buried end skirt)
        // wherever a sidewalk terminates at a hub rim, town square border, or dead-end street!
        void EmitSidewalkCap(
            RoadStation st, Vector3 outwardAlongRoad, float wEdge, float drop, float uEnd, bool isLeftSide)
        {
            float sideSign = isLeftSide ? -1f : 1f;
            float minC = isAlley ? 0.11f : 0.145f;
            float maxC = isAlley ? 0.28f : 0.34f;
            float capLen = 0.70f;
            float uCap = uEnd + capLen / RoadTileMeters;

            Vector3 dir = outwardAlongRoad - st.Up * Vector3.Dot(outwardAlongRoad, st.Up);
            if (dir.LengthSquared() < 1e-6f) return;
            dir = Vector3.Normalize(dir);

            Vector3 pRoad = ConformPaved(st.Position + st.Right * (sideSign * wEdge) + st.Up * (edgeH - drop), st.Up, minC, maxC);
            Vector3 pCurb = ConformPaved(st.Position + st.Right * (sideSign * (wEdge + 0.18f)) + st.Up * swH, st.Up, minC + 0.06f, maxC + 0.10f);
            Vector3 pOut  = ConformPaved(st.Position + st.Right * (sideSign * (wEdge + 0.18f + sidewalkW)) + st.Up * swH, st.Up, minC + 0.04f, maxC + 0.08f);
            Vector3 pSkt  = BurySkirt(st.Position + st.Right * (sideSign * (wEdge + 0.18f + sidewalkW + skirtW)), st.Up, 0.35f);

            // Tapered bullnose tip extends `capLen` past the sidewalk end, sloping gently (~7 deg) down to road edge height!
            Vector3 tipBase = st.Position + dir * capLen;
            Vector3 tRoad = ConformPaved(tipBase + st.Right * (sideSign * wEdge) + st.Up * (edgeH - drop), st.Up, minC, maxC);
            Vector3 tCurb = ConformPaved(tipBase + st.Right * (sideSign * (wEdge + 0.18f)) + st.Up * (edgeH - drop + 0.015f), st.Up, minC, maxC);
            // Slightly chamfer the outer corner inward by 0.24 m for a crisp rounded/beveled medieval stone return!
            Vector3 tOut  = ConformPaved(tipBase + st.Right * (sideSign * (wEdge + 0.18f + sidewalkW - 0.24f)) + st.Up * (edgeH - drop + 0.01f), st.Up, minC, maxC);
            // Gentle walkable skirt angles (< 22 deg) so walking across a curb return NEVER triggers scramble/climb!
            Vector3 tSkt  = BurySkirt(tipBase + dir * 0.55f + st.Right * (sideSign * (wEdge + 0.18f + sidewalkW + skirtW * 0.75f)), st.Up, 0.12f);
            Vector3 tFrontSkt = BurySkirt(tipBase + dir * 0.55f + st.Right * (sideSign * (wEdge + 0.18f + sidewalkW * 0.45f)), st.Up, 0.10f);

            // Ensure upward/outward winding regardless of start-cap vs end-cap orientation
            bool fwdCap = Vector3.Dot(Vector3.Cross(st.Right * sideSign, dir), st.Up) > 0f;
            void OrientedQuad(Vector3 q0, Vector3 q1, Vector3 q2, Vector3 q3, float ua, float ub, Strip s, float a0, float a1)
            {
                Vector3 n = Vector3.Cross(q1 - q0, q2 - q0);
                if (Vector3.Dot(n, st.Up) >= 0f)
                    acc.QuadFeathered(q0, q1, q2, q3, ua, ub, s, a0, a1);
                else
                    acc.QuadFeathered(q3, q2, q1, q0, ub, ua, s, a1, a0);
            }
            // Sloped stone flagstone ramp top + granite curb lip + outer skirt + front buried apron
            OrientedQuad(pCurb, tCurb, tOut, pOut, uEnd, uCap, RoadSidewalk, 0.92f, 0.72f);
            OrientedQuad(pRoad, tRoad, tCurb, pCurb, uEnd, uCap, RoadCurb, 0.78f, 0.85f);
            OrientedQuad(pOut, tOut, tSkt, pSkt, uEnd, uCap, RoadCurb, 0.50f, 0.05f);
            OrientedQuad(tCurb, tOut, tSkt, tFrontSkt, uEnd, uCap, RoadCurb, 0.65f, 0.05f);
            _ = fwdCap;
        }

        for (int i = 0; i < segCount; i++)
        {
            if (!emitSeg[i]) continue;
            var a = workStations[i];
            var b = workStations[i + 1];

            float u0 = a.DistanceMeters / RoadTileMeters;
            float u1 = b.DistanceMeters / RoadTileMeters;
            float dropA = HubApronDrop(a.DistanceMeters);
            float dropB = HubApronDrop(b.DistanceMeters);

            if (isMudOrDirt)
            {
                // Flush, ground-hugging dirt/mud decal ribbon riding cleanly above the -9 cm tucked roadbed (so it looks
                // flush with surrounding grass while clearing LOD0/LOD1 terrain mesh triangles cleanly — ZERO disappearing!).
                float wLA = OrganicHalf(a.DistanceMeters, PhaseL), wLB = OrganicHalf(b.DistanceMeters, PhaseL);
                float wRA = OrganicHalf(a.DistanceMeters, PhaseR), wRB = OrganicHalf(b.DistanceMeters, PhaseR);
                float hCore  = isAlley ? 0.105f : 0.125f;
                float hMid   = isAlley ? 0.095f : 0.112f;
                float hEdge  = isAlley ? 0.072f : 0.085f;
                float hVerge = -0.045f; // gentle flush tuck into ground (dissolved via Perlin dither before dipping!)

                // Clamp lateral terrain elevation delta relative to centerline so mud paths NEVER fold into vertical black creases!
                Vector3 HugClamped(Vector3 pt, Vector3 up, float clearance, Vector3 centerRef, float maxDelta)
                {
                    Vector3 g = HugGround(pt, up, clearance);
                    float dy = Vector3.Dot(g - centerRef, up);
                    float clamped = Math.Clamp(dy, -maxDelta, maxDelta);
                    return g + up * (clamped - dy);
                }

                // Per-vertex ground conforming across the full road cross-section: ZERO terrain clipping on hills/ridges!
                Vector3 mCenterA = HugGround(a.Position, a.Up, hCore - dropA * 0.35f);
                Vector3 mCenterB = HugGround(b.Position, b.Up, hCore - dropB * 0.35f);
                float latMax = isAlley ? 0.14f : 0.28f;
                Vector3 aMidL    = HugClamped(a.Position - a.Right * (wLA * 0.52f), a.Up, hMid - dropA * 0.35f, mCenterA, latMax * 0.65f);
                Vector3 bMidL    = HugClamped(b.Position - b.Right * (wLB * 0.52f), b.Up, hMid - dropB * 0.35f, mCenterB, latMax * 0.65f);
                Vector3 aMidR    = HugClamped(a.Position + a.Right * (wRA * 0.52f), a.Up, hMid - dropA * 0.35f, mCenterA, latMax * 0.65f);
                Vector3 bMidR    = HugClamped(b.Position + b.Right * (wRB * 0.52f), b.Up, hMid - dropB * 0.35f, mCenterB, latMax * 0.65f);
                Vector3 aEdgeL   = HugClamped(a.Position - a.Right * (wLA * 0.98f), a.Up, hEdge - dropA * 0.40f, mCenterA, latMax);
                Vector3 bEdgeL   = HugClamped(b.Position - b.Right * (wLB * 0.98f), b.Up, hEdge - dropB * 0.40f, mCenterB, latMax);
                Vector3 aEdgeR   = HugClamped(a.Position + a.Right * (wRA * 0.98f), a.Up, hEdge - dropA * 0.40f, mCenterA, latMax);
                Vector3 bEdgeR   = HugClamped(b.Position + b.Right * (wRB * 0.98f), b.Up, hEdge - dropB * 0.40f, mCenterB, latMax);
                Vector3 aSktL    = HugClamped(a.Position - a.Right * (wLA + skirtW * 0.72f), a.Up, hVerge, mCenterA, latMax + 0.16f);
                Vector3 bSktL    = HugClamped(b.Position - b.Right * (wLB + skirtW * 0.72f), b.Up, hVerge, mCenterB, latMax + 0.16f);
                Vector3 aSktR    = HugClamped(a.Position + a.Right * (wRA + skirtW * 0.72f), a.Up, hVerge, mCenterA, latMax + 0.16f);
                Vector3 bSktR    = HugClamped(b.Position + b.Right * (wRB + skirtW * 0.72f), b.Up, hVerge, mCenterB, latMax + 0.16f);

                float v0 = roadStrip.V0, v1 = roadStrip.V1;
                float vMid = (v0 + v1) * 0.5f;
                float vQ1 = v0 + (v1 - v0) * 0.25f;
                float vQ3 = v0 + (v1 - v0) * 0.75f;

                // Taper mud/dirt alley ends smoothly into the grass meadow so footpaths never end in a chopped rectangle!
                float EndFade(float dist) => isAlley ? Math.Clamp((totalLen - dist) / 3.0f, 0f, 1f) : 1f;
                float fA = EndFade(a.DistanceMeters), fB = EndFade(b.DistanceMeters);
                float efA = fA * fA * (3f - 2f * fA), efB = fB * fB * (3f - 2f * fB);
                // Flush flat cross-section whose per-vertex alpha feathers both laterally (1.0->0.76->0.0) & longitudinally at alley tips!
                acc.QuadFeathered4(mCenterA, mCenterB, bMidL,  aMidL,  u0, u1, new Strip(vMid, vQ3), 1.00f * efA, 1.00f * efB, 0.96f * efB, 0.96f * efA, flipV: true);
                acc.QuadFeathered4(aMidL,    bMidL,    bEdgeL, aEdgeL, u0, u1, new Strip(vQ3,  v1),  0.96f * efA, 0.96f * efB, 0.76f * efB, 0.76f * efA, flipV: true);
                acc.QuadFeathered4(aEdgeL,   bEdgeL,   bSktL,  aSktL,  u0, u1, new Strip(vQ3,  v1),  0.76f * efA, 0.76f * efB, 0.00f,       0.00f,       flipV: true);

                acc.QuadFeathered4(aMidR,    bMidR,    mCenterB, mCenterA, u0, u1, new Strip(vQ1, vMid), 0.96f * efA, 0.96f * efB, 1.00f * efB, 1.00f * efA, flipV: true);
                acc.QuadFeathered4(aEdgeR,   bEdgeR,   bMidR,    aMidR,    u0, u1, new Strip(v0,  vQ1),  0.76f * efA, 0.76f * efB, 0.96f * efB, 0.96f * efA, flipV: true);
                acc.QuadFeathered4(aSktR,    bSktR,    bEdgeR,   aEdgeR,   u0, u1, new Strip(v0,  vQ1),  0.00f,       0.00f,       0.76f * efB, 0.76f * efA, flipV: true);
                continue;
            }

            // Subtle hand-laid medieval road width irregularity (breaks robotic straight edges!)
            float wA = baseHalf + MathF.Sin(a.DistanceMeters * 0.23f + 0.7f + PhaseL) * (isAlley ? 0.16f : 0.26f);
            float wB = baseHalf + MathF.Sin(b.DistanceMeters * 0.23f + 0.7f + PhaseL) * (isAlley ? 0.16f : 0.26f);

            // Main crowned paved road surface with 5 transverse stations (L, QL, C, QR, R) conforming smoothly to graded terrain
            // (never dips below ground facets AND never floats high off downhill slopes!)
            float minClear = isAlley ? 0.11f : 0.145f;
            float maxClear = isAlley ? 0.28f : 0.34f;
            float midH = (crownH + edgeH) * 0.5f + 0.012f;
            Vector3 aL  = ConformPaved(a.Position - a.Right * wA + a.Up * (edgeH - dropA), a.Up, minClear, maxClear);
            Vector3 aQL = ConformPaved(a.Position - a.Right * (wA * 0.5f) + a.Up * (midH - dropA), a.Up, minClear + 0.018f, maxClear + 0.04f);
            Vector3 aC  = ConformPaved(a.Position + a.Up * (crownH - dropA), a.Up, minClear + 0.032f, maxClear + 0.06f);
            Vector3 aQR = ConformPaved(a.Position + a.Right * (wA * 0.5f) + a.Up * (midH - dropA), a.Up, minClear + 0.018f, maxClear + 0.04f);
            Vector3 aR  = ConformPaved(a.Position + a.Right * wA + a.Up * (edgeH - dropA), a.Up, minClear, maxClear);
            Vector3 bL  = ConformPaved(b.Position - b.Right * wB + b.Up * (edgeH - dropB), b.Up, minClear, maxClear);
            Vector3 bQL = ConformPaved(b.Position - b.Right * (wB * 0.5f) + b.Up * (midH - dropB), b.Up, minClear + 0.018f, maxClear + 0.04f);
            Vector3 bC  = ConformPaved(b.Position + b.Up * (crownH - dropB), b.Up, minClear + 0.032f, maxClear + 0.06f);
            Vector3 bQR = ConformPaved(b.Position + b.Right * (wB * 0.5f) + b.Up * (midH - dropB), b.Up, minClear + 0.018f, maxClear + 0.04f);
            Vector3 bR  = ConformPaved(b.Position + b.Right * wB + b.Up * (edgeH - dropB), b.Up, minClear, maxClear);

            float vMidP = (roadStrip.V0 + roadStrip.V1) * 0.5f;
            float vQ1P = roadStrip.V0 + (roadStrip.V1 - roadStrip.V0) * 0.25f;
            float vQ3P = roadStrip.V0 + (roadStrip.V1 - roadStrip.V0) * 0.75f;
            float shoulderAlpha = paved ? 0.84f : 0.56f;
            float leftShoulderAlpha = (paved && !emitLeftArr[i]) ? 1.0f : shoulderAlpha;
            float rightShoulderAlpha = (paved && !emitRightArr[i]) ? 1.0f : shoulderAlpha;
            float midAlpha = 0.96f;
            if (surface == RoadSurfaceKind.Cobble)
            {
                // Cobble strip is 100% seamless in both X & Y: run V monotonically across BOTH halves
                // (R->QR->C wraps seamlessly from V1 into V0 at C->QL->L) so texel density stays 2x sharp with ZERO centerline mirror seam!
                acc.QuadFeathered(aC, bC, bQL, aQL, u0, u1, new Strip(roadStrip.V0, vMidP), 1.0f, midAlpha, flipV: true);
                acc.QuadFeathered(aQL, bQL, bL, aL, u0, u1, new Strip(vMidP, roadStrip.V1), midAlpha, leftShoulderAlpha, flipV: true);
                acc.QuadFeathered(aQR, bQR, bC, aC, u0, u1, new Strip(vMidP, roadStrip.V1), midAlpha, 1.0f, flipV: true);
                acc.QuadFeathered(aR, bR, bQR, aQR, u0, u1, new Strip(roadStrip.V0, vMidP), rightShoulderAlpha, midAlpha, flipV: true);
            }
            else
            {
                acc.QuadFeathered(aC, bC, bQL, aQL, u0, u1, new Strip(vMidP, vQ3P), 1.0f, midAlpha, flipV: true);
                acc.QuadFeathered(aQL, bQL, bL, aL, u0, u1, new Strip(vQ3P, roadStrip.V1), midAlpha, leftShoulderAlpha, flipV: true);
                acc.QuadFeathered(aQR, bQR, bC, aC, u0, u1, new Strip(vQ1P, vMidP), midAlpha, 1.0f, flipV: true);
                acc.QuadFeathered(aR, bR, bQR, aQR, u0, u1, new Strip(roadStrip.V0, vQ1P), rightShoulderAlpha, midAlpha, flipV: true);
            }

            // Emit raised curbs & sidewalks with intentional beveled granite cutoff caps wherever a sidewalk starts or ends!
            bool emitLeftSw = emitLeftArr[i];
            bool emitRightSw = emitRightArr[i];
            if (emitLeftSw || emitRightSw)
            {
                Vector3 segFwd = b.Position - a.Position;
                if (emitLeftSw)
                {
                    Vector3 aLCurbTop = ConformPaved(a.Position - a.Right * (wA + 0.18f) + a.Up * swH, a.Up, minClear + 0.06f, maxClear + 0.10f);
                    Vector3 bLCurbTop = ConformPaved(b.Position - b.Right * (wB + 0.18f) + b.Up * swH, b.Up, minClear + 0.06f, maxClear + 0.10f);
                    Vector3 aLSwOut   = ConformPaved(a.Position - a.Right * (wA + 0.18f + sidewalkW) + a.Up * swH, a.Up, minClear + 0.04f, maxClear + 0.08f);
                    Vector3 bLSwOut   = ConformPaved(b.Position - b.Right * (wB + 0.18f + sidewalkW) + b.Up * swH, b.Up, minClear + 0.04f, maxClear + 0.08f);
                    Vector3 aLSkirt   = BurySkirt(a.Position - a.Right * (wA + 0.18f + sidewalkW + skirtW), a.Up, 0.35f);
                    Vector3 bLSkirt   = BurySkirt(b.Position - b.Right * (wB + 0.18f + sidewalkW + skirtW), b.Up, 0.35f);

                    acc.QuadFeathered(aL, bL, bLCurbTop, aLCurbTop, u0, u1, RoadCurb, 0.72f, 0.90f);
                    acc.QuadFeathered(aLCurbTop, bLCurbTop, bLSwOut, aLSwOut, u0, u1, RoadSidewalk, 0.92f, 0.56f);
                    acc.QuadFeathered(aLSwOut, bLSwOut, bLSkirt, aLSkirt, u0, u1, RoadCurb, 0.45f, 0.05f);

                    if (i == 0 || !emitLeftArr[i - 1])
                        EmitSidewalkCap(a, -segFwd, wA, dropA, u0, isLeftSide: true);
                    if (i == segCount - 1 || !emitLeftArr[i + 1])
                        EmitSidewalkCap(b, segFwd, wB, dropB, u1, isLeftSide: true);
                }
                if (emitRightSw)
                {
                    Vector3 aRCurbTop = ConformPaved(a.Position + a.Right * (wA + 0.18f) + a.Up * swH, a.Up, minClear + 0.06f, maxClear + 0.10f);
                    Vector3 bRCurbTop = ConformPaved(b.Position + b.Right * (wB + 0.18f) + b.Up * swH, b.Up, minClear + 0.06f, maxClear + 0.10f);
                    Vector3 aRSwOut   = ConformPaved(a.Position + a.Right * (wA + 0.18f + sidewalkW) + a.Up * swH, a.Up, minClear + 0.04f, maxClear + 0.08f);
                    Vector3 bRSwOut   = ConformPaved(b.Position + b.Right * (wB + 0.18f + sidewalkW) + b.Up * swH, b.Up, minClear + 0.04f, maxClear + 0.08f);
                    Vector3 aRSkirt   = BurySkirt(a.Position + a.Right * (wA + 0.18f + sidewalkW + skirtW), a.Up, 0.35f);
                    Vector3 bRSkirt   = BurySkirt(b.Position + b.Right * (wB + 0.18f + sidewalkW + skirtW), b.Up, 0.35f);

                    acc.QuadFeathered(aRCurbTop, bRCurbTop, bR, aR, u0, u1, RoadCurb, 0.90f, 0.72f);
                    acc.QuadFeathered(aRSwOut, bRSwOut, bRCurbTop, aRCurbTop, u0, u1, RoadSidewalk, 0.56f, 0.92f);
                    acc.QuadFeathered(aRSkirt, bRSkirt, bRSwOut, aRSwOut, u0, u1, RoadCurb, 0.05f, 0.45f);

                    if (i == 0 || !emitRightArr[i - 1])
                        EmitSidewalkCap(a, -segFwd, wA, dropA, u0, isLeftSide: false);
                    if (i == segCount - 1 || !emitRightArr[i + 1])
                        EmitSidewalkCap(b, segFwd, wB, dropB, u1, isLeftSide: false);
                }
            }
            else if (!paved)
            {
                // Cobble alley outer ground-hugging skirts
                Vector3 aLSkirt = BurySkirt(a.Position - a.Right * (wA + skirtW), a.Up, 0.35f);
                Vector3 bLSkirt = BurySkirt(b.Position - b.Right * (wB + skirtW), b.Up, 0.35f);
                Vector3 aRSkirt = BurySkirt(a.Position + a.Right * (wA + skirtW), a.Up, 0.35f);
                Vector3 bRSkirt = BurySkirt(b.Position + b.Right * (wB + skirtW), b.Up, 0.35f);

                acc.QuadFeathered(aL, bL, bLSkirt, aLSkirt, u0, u1, roadStrip, 0.52f, 0.05f);
                acc.QuadFeathered(aRSkirt, bRSkirt, bR, aR, u0, u1, roadStrip, 0.05f, 0.52f);
            }
        }

        return (acc.Verts.ToArray(), acc.Indices.ToArray());
    }

    /// <summary>
    /// Builds a terrain-conforming medieval Town Square (Marktplatz) paving mesh filling a closed road loop,
    /// using a 1.6 m subdivided 1:1 planar grid clipped to the loop polygon so cobbles NEVER stretch and NEVER clip hilly terrain!
    /// </summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildTownSquare(
        Vector3 centerLocal,
        Vector3 upLocal,
        IReadOnlyList<Vector3> ringInnerLocal,
        IReadOnlyList<Vector3> ringOuterLocal,
        RoadSurfaceKind surface,
        Func<Vector3, Vector3>? snapToGround = null)
    {
        if (ringOuterLocal.Count < 3)
            return (Array.Empty<Vertex>(), Array.Empty<uint>());
        var acc = new MeshAcc { IsRoad = true };
        var strip = surface switch
        {
            RoadSurfaceKind.Asphalt => RoadAsphalt,
            RoadSurfaceKind.Cobble => RoadCobble,
            _ => RoadDirt
        };
        float lift = surface == RoadSurfaceKind.Dirt ? 0.125f : 0.155f;

        // Orthonormal 2D tangent frame across the plaza
        Vector3 refAx = MathF.Abs(upLocal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX;
        Vector3 tU = Vector3.Normalize(Vector3.Cross(refAx, upLocal));
        Vector3 tV = Vector3.Cross(upLocal, tU);

        // Project outer loop polygon into 2D (u, v) tangent space + compute AABB
        int n = ringOuterLocal.Count;
        var poly = new Vector2[n];
        float minU = float.MaxValue, maxU = float.MinValue, minV = float.MaxValue, maxV = float.MinValue;
        for (int i = 0; i < n; i++)
        {
            Vector3 d = ringOuterLocal[i] - centerLocal;
            float u = Vector3.Dot(d, tU);
            float v = Vector3.Dot(d, tV);
            poly[i] = new Vector2(u, v);
            if (u < minU) minU = u;
            if (u > maxU) maxU = u;
            if (v < minV) minV = v;
            if (v > maxV) maxV = v;
        }

        bool InsidePoly(float px, float py)
        {
            bool inside = false;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                if (((poly[i].Y > py) != (poly[j].Y > py)) &&
                    (px < (poly[j].X - poly[i].X) * (py - poly[i].Y) / (poly[j].Y - poly[i].Y + 1e-6f) + poly[i].X))
                    inside = !inside;
            }
            return inside;
        }

        // Clamp any slightly-outside boundary grid vertex neatly onto the nearest polygon edge so the plaza fits roads snugly!
        Vector2 ClampToPoly(float px, float py)
        {
            if (InsidePoly(px, py)) return new Vector2(px, py);
            Vector2 pt = new(px, py);
            Vector2 best = pt;
            float bestD2 = float.MaxValue;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                Vector2 a = poly[j], b = poly[i], ab = b - a;
                float ab2 = ab.LengthSquared();
                float t = ab2 > 1e-6f ? Math.Clamp(Vector2.Dot(pt - a, ab) / ab2, 0f, 1f) : 0f;
                Vector2 proj = a + ab * t;
                float d2 = Vector2.DistanceSquared(pt, proj);
                if (d2 < bestD2) { bestD2 = d2; best = proj; }
            }
            return best;
        }

        Vector3 SqPt(Vector2 uv)
        {
            Vector3 p = centerLocal + tU * uv.X + tV * uv.Y;
            if (snapToGround != null)
                return snapToGround(p) + upLocal * lift;
            return p + upLocal * lift;
        }

        // 2.6 m non-mirrored grid with golden-ratio per-row U offset (ZERO horizontal accordion stripes!)
        // Outer perimeter vertices sit 2.5 cm below road deck height so perimeter roads blend over the rim with zero Z-fighting!
        float cell = RoadTileMeters * 0.85f;
        int gx0 = (int)MathF.Floor(minU / cell) - 1;
        int gx1 = (int)MathF.Ceiling(maxU / cell) + 1;
        int gz0 = (int)MathF.Floor(minV / cell) - 1;
        int gz1 = (int)MathF.Ceiling(maxV / cell) + 1;

        for (int gz = gz0; gz < gz1; gz++)
        {
            float z0 = gz * cell, z1 = (gz + 1) * cell;
            // Monotonic V0 -> V1 on EVERY row + golden-ratio U stagger breaks all banding & mirror symmetry!
            float v0 = strip.V0;
            float v1 = strip.V1;
            float uRowShift = MathF.IEEERemainder(gz * 0.618034f, 1.0f);
            float VOf(float z) => v0 + (v1 - v0) * Math.Clamp((z - z0) / cell, 0f, 1f);

            for (int gx = gx0; gx < gx1; gx++)
            {
                float x0 = gx * cell, x1 = (gx + 1) * cell;
                float cx = (x0 + x1) * 0.5f, cz = (z0 + z1) * 0.5f;
                if (!InsidePoly(cx, cz) && !InsidePoly(x0, z0) && !InsidePoly(x1, z0) && !InsidePoly(x1, z1) && !InsidePoly(x0, z1))
                    continue;

                bool in00 = InsidePoly(x0, z0), in10 = InsidePoly(x1, z0), in11 = InsidePoly(x1, z1), in01 = InsidePoly(x0, z1);
                Vector2 c00 = in00 ? new Vector2(x0, z0) : ClampToPoly(x0, z0);
                Vector2 c10 = in10 ? new Vector2(x1, z0) : ClampToPoly(x1, z0);
                Vector2 c11 = in11 ? new Vector2(x1, z1) : ClampToPoly(x1, z1);
                Vector2 c01 = in01 ? new Vector2(x0, z1) : ClampToPoly(x0, z1);

                Vector3 p00 = SqPt(c00) - (in00 ? Vector3.Zero : upLocal * 0.025f);
                Vector3 p10 = SqPt(c10) - (in10 ? Vector3.Zero : upLocal * 0.025f);
                Vector3 p11 = SqPt(c11) - (in11 ? Vector3.Zero : upLocal * 0.025f);
                Vector3 p01 = SqPt(c01) - (in01 ? Vector3.Zero : upLocal * 0.025f);

                // Ensure upward-facing (+upLocal) winding
                bool ccw = Vector3.Dot(Vector3.Cross(p10 - p00, p11 - p00), upLocal) >= 0f;
                if (ccw)
                {
                    acc.QuadUV(p00, p10, p11, p01,
                        new(c00.X / RoadTileMeters + uRowShift, VOf(c00.Y)),
                        new(c10.X / RoadTileMeters + uRowShift, VOf(c10.Y)),
                        new(c11.X / RoadTileMeters + uRowShift, VOf(c11.Y)),
                        new(c01.X / RoadTileMeters + uRowShift, VOf(c01.Y)));
                }
                else
                {
                    acc.QuadUV(p00, p01, p11, p10,
                        new(c00.X / RoadTileMeters + uRowShift, VOf(c00.Y)),
                        new(c01.X / RoadTileMeters + uRowShift, VOf(c01.Y)),
                        new(c11.X / RoadTileMeters + uRowShift, VOf(c11.Y)),
                        new(c10.X / RoadTileMeters + uRowShift, VOf(c10.Y)));
                }
            }
        }
        return (acc.Verts.ToArray(), acc.Indices.ToArray());
    }

    /// <summary>Builds a circular paved intersection / plaza hub disc using a subdivided 1:1 planar grid (zero pie-wedge or UV-fold stretching!).</summary>
    public static (Vertex[] Vertices, uint[] Indices) BuildIntersectionHub(float radius, RoadSurfaceKind surface, Func<Vector3, float>? groundYAt = null)
    {
        var acc = new MeshAcc { IsRoad = true };
        var strip = surface switch
        {
            RoadSurfaceKind.Asphalt => RoadAsphalt,
            RoadSurfaceKind.Cobble => RoadCobble,
            RoadSurfaceKind.Mud => RoadMud,
            _ => RoadDirt
        };
        bool isDirt = surface is RoadSurfaceKind.Dirt or RoadSurfaceKind.Mud;
        const int segs = 24;
        float rInner = MathF.Max(1.8f, radius);
        float rOuter = rInner + 0.9f;
        // Sit smoothly flush with incoming road crowns (0.205..0.175 m paved, 0.130..0.105 m dirt) -> zero step or ring curb!
        float hCenter = isDirt ? 0.130f : 0.205f;
        float hEdge   = isDirt ? 0.105f : 0.175f;
        float hSkirt  = isDirt ? -0.05f : -0.30f;

        // Build a clean 2D grid aligned strictly to RoadTileMeters half-cells so ping-pong V never folds inside a single quad!
        float cell = RoadTileMeters * 0.5f; // 1.6 m -> every quad maps monotonically onto [V0..V1] or [V1..V0] at exact 1:1 scale!
        int halfN = (int)MathF.Ceiling(rInner / cell);
        Vector3 HubPt(float x, float z)
        {
            float d = MathF.Sqrt(x * x + z * z);
            if (d > rInner) { float sc = rInner / d; x *= sc; z *= sc; d = rInner; }
            float t = Math.Clamp(d / rInner, 0f, 1f);
            float y = hCenter + (hEdge - hCenter) * (t * t);
            if (groundYAt != null)
            {
                float gy = groundYAt(new Vector3(x, 0f, z));
                y = isDirt ? (gy + y) : Math.Clamp(y, gy + 0.15f, gy + 0.30f);
            }
            return new Vector3(x, y, z);
        }

        for (int gz = -halfN; gz < halfN; gz++)
        {
            float z0 = gz * cell, z1 = (gz + 1) * cell;
            // Monotonic V0 -> V1 + golden-ratio row U stagger prevents mirror-accordion banding on hubs too!
            float v0 = strip.V0;
            float v1 = strip.V1;
            float uRowShift = MathF.IEEERemainder(gz * 0.618034f, 1.0f);
            for (int gx = -halfN; gx < halfN; gx++)
            {
                float x0 = gx * cell, x1 = (gx + 1) * cell;
                float cx = (x0 + x1) * 0.5f, cz = (z0 + z1) * 0.5f;
                if (cx * cx + cz * cz > (rInner + cell * 0.45f) * (rInner + cell * 0.45f)) continue;

                Vector3 p00 = HubPt(x0, z0);
                Vector3 p10 = HubPt(x1, z0);
                Vector3 p11 = HubPt(x1, z1);
                Vector3 p01 = HubPt(x0, z1);
                // Recompute exact planar U/V at clamped boundary points so curved rim stones never squish
                float VOf(float z)
                {
                    float frac = Math.Clamp((z - z0) / cell, 0f, 1f);
                    return v0 + (v1 - v0) * frac;
                }
                acc.QuadUV(p00, p01, p11, p10,
                    new(p00.X / RoadTileMeters + uRowShift, VOf(p00.Z)),
                    new(p01.X / RoadTileMeters + uRowShift, VOf(p01.Z)),
                    new(p11.X / RoadTileMeters + uRowShift, VOf(p11.Z)),
                    new(p10.X / RoadTileMeters + uRowShift, VOf(p10.Z)));
            }
        }

        // Smooth feathered outer skirt rim around the circular hub perimeter
        for (int i = 0; i < segs; i++)
        {
            float a0 = MathF.Tau * i / segs;
            float a1 = MathF.Tau * (i + 1) / segs;
            Vector3 p0 = HubPt(MathF.Cos(a0) * rInner, MathF.Sin(a0) * rInner);
            Vector3 p1 = HubPt(MathF.Cos(a1) * rInner, MathF.Sin(a1) * rInner);
            float sx0 = MathF.Cos(a0) * rOuter, sz0 = MathF.Sin(a0) * rOuter;
            float sx1 = MathF.Cos(a1) * rOuter, sz1 = MathF.Sin(a1) * rOuter;
            Vector3 s0 = new(sx0, (groundYAt?.Invoke(new Vector3(sx0, 0f, sz0)) ?? 0f) + hSkirt, sz0);
            Vector3 s1 = new(sx1, (groundYAt?.Invoke(new Vector3(sx1, 0f, sz1)) ?? 0f) + hSkirt, sz1);
            float u0 = (a0 * rInner) / RoadTileMeters;
            float u1 = (a1 * rInner) / RoadTileMeters;
            if (isDirt)
                acc.QuadFeathered(p1, s1, s0, p0, u0, u1, strip, 0.72f, 0.0f);
            else
                acc.QuadFeathered(p1, s1, s0, p0, u0, u1, RoadCurb, 0.92f, 0.08f);
        }

        return (acc.Verts.ToArray(), acc.Indices.ToArray());
    }
}
