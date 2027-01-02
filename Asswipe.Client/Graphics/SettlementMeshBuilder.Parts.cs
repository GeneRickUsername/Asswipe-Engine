using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
using static Asswipe.Client.Graphics.TrimSheetGenerator;

namespace Asswipe.Client.Graphics;

/// <summary>The parts that not every town house has: more roofs, bare bricks, outside steps, balconies, clocks, buttresses and belfries.</summary>
public static partial class SettlementMeshBuilder
{
    /// <summary>How much of the height of a mansard roof is its steep part.</summary>
    private const float MansardBreak = 0.72f;
    private static float MansardStep(float halfWidth, float halfDepth) => MathF.Min(1.1f, MathF.Min(halfWidth, halfDepth) * 0.4f);

    private sealed partial class MeshAcc
    {
        public readonly List<Vector3[]> OutsideSteps = new();

        private static Vector3 Flat(Vector2 v, float y = 0f) => new(v.X, y, v.Y);

        /// <summary>A quad that is seen from the side <paramref name="seen"/> points to.</summary>
        private void Facing(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 seen, Strip strip)
        {
            float along = MathF.Max((b - a).Length(), (c - d).Length()) / TileMeters;
            if (Vector3.Dot(Vector3.Cross(b - a, c - a) + Vector3.Cross(c - a, d - a), seen) >= 0f) Quad(a, b, c, d, 0f, along, strip);
            else Quad(b, a, d, c, 0f, along, strip);
        }

        /// <summary>A box of three half edges, which may point anywhere.</summary>
        private void Bar(Vector3 center, Vector3 x, Vector3 y, Vector3 z, Strip strip)
        {
            foreach (float s in new[] { 1f, -1f })
            {
                Facing(center + z * s - x - y, center + z * s + x - y, center + z * s + x + y, center + z * s - x + y, z * s, strip);
                Facing(center + x * s - z - y, center + x * s + z - y, center + x * s + z + y, center + x * s - z + y, x * s, strip);
                Facing(center + y * s - x - z, center + y * s + x - z, center + y * s + x + z, center + y * s - x + z, y * s, strip);
            }
        }

        // -----------------------------------------------------------------------------------------------------
        // Roofs
        // -----------------------------------------------------------------------------------------------------

        /// <param name="longer">How much further it goes toward the house that it stands <paramref name="against"/> the other side of.</param>
        public void Roofed(HouseRoof roof, HouseFloor top, float y, float longer, HouseSide? against)
        {
            var (verts, boxes, doors, windows, stairs) = (Verts.Count, Colliders.Count, Doors.Count, Windows.Count, Stairs.Count);
            float w = roof.Turned ? top.Depth : top.Width, d = roof.Turned ? top.Width : top.Depth, from = y + roof.Lift;
            var dormers = roof.Dormers.Select(o => new DormerCut(o.Along, o.Width)).ToArray();
            switch (roof.Kind)
            {
                case HouseRoofKind.Hip: HipRoof(w, d, y, from, roof.Height, roof.Overhang, dormers); break;
                case HouseRoofKind.Pyramid: PyramidRoof(w, d, y, from, roof.Height, roof.Overhang); break;
                case HouseRoofKind.Mansard: MansardRoof(w, d, y, from, roof.Height, roof.Overhang); break;
                case HouseRoofKind.Onion: OnionRoof(w, d, y, roof.Height); break;
                case HouseRoofKind.Flat: Battlements(w, d, y, roof.Height); break;
                default: GableRoof(w + longer, d, y, from, roof.Height, roof.Overhang, dormers); break;
            }
            var by = against is { } side ? Flat(HouseDesigns.Outward(side)) * (-longer * 0.5f) : Vector3.Zero;
            if (roof.Turned) Move(verts, boxes, doors, windows, stairs, p => new Vector3(p.Z, p.Y, -p.X) + by, n => new(n.Z, n.Y, -n.X), MathF.PI * 0.5f);
            else if (by != Vector3.Zero) Move(verts, boxes, doors, windows, stairs, p => p + by, n => n, 0f);
        }

        private void PyramidRoof(float w, float d, float yWall, float y, float high, float overhang)
        {
            float x = w * 0.5f + overhang, z = d * 0.5f + overhang;
            Vector3 tip = new(0f, y + high, 0f), a = new(-x, y, z), b = new(x, y, z), c = new(x, y, -z), e = new(-x, y, -z);
            RoofSlab(a, b, tip, tip, 0f, x * 2f / TileMeters, Roof);
            RoofSlab(b, c, tip, tip, 0f, z * 2f / TileMeters, Roof);
            RoofSlab(c, e, tip, tip, 0f, x * 2f / TileMeters, Roof);
            RoofSlab(e, a, tip, tip, 0f, z * 2f / TileMeters, Roof);
            RoofWalls(w, d, yWall, (px, pz) => y + high * (1f - MathF.Max(MathF.Abs(px) / x, MathF.Abs(pz) / z)));
            Needle(tip - Vector3.UnitY * 0.1f, MathF.Min(1.6f, 0.5f + high * 0.08f));
        }

        private void Needle(Vector3 from, float high)
        {
            Box(from.X, from.Y, from.Z, 0.08f, high, 0.08f, Accent, Accent);
            Box(from.X, from.Y + high * 0.45f, from.Z, 0.22f, 0.2f, 0.22f, Accent, Accent, bottom: true);
        }

        private void MansardRoof(float w, float d, float yWall, float y, float high, float overhang)
        {
            float x = w * 0.5f + overhang, z = d * 0.5f + overhang, step = MansardStep(x, z), low = high * MansardBreak;
            float ix = x - step, iz = z - step, ridge = MathF.Min(ix, iz), rx = ix - ridge, rz = iz - ridge;
            Vector3[] outer = [new(-x, y, z), new(x, y, z), new(x, y, -z), new(-x, y, -z)];
            Vector3[] inner = [new(-ix, y + low, iz), new(ix, y + low, iz), new(ix, y + low, -iz), new(-ix, y + low, -iz)];
            Vector3[] peak = [new(-rx, y + high, rz), new(rx, y + high, rz), new(rx, y + high, -rz), new(-rx, y + high, -rz)];
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4;
                float u = (outer[j] - outer[i]).Length() / TileMeters;
                RoofSlab(outer[i], outer[j], inner[j], inner[i], 0f, u, Roof);
                RoofSlab(inner[i], inner[j], peak[j], peak[i], 0f, u, Roof);
            }
            RoofWalls(w, d, yWall, (px, pz) =>
            {
                float into = MathF.Min(x - MathF.Abs(px), z - MathF.Abs(pz));
                return into < step ? y + low * into / step : y + low + (high - low) * (into - step) / ridge;
            });
            Box(0f, y + low - 0.05f, iz, ix * 2f + 0.2f, 0.14f, 0.2f, Cornice, Cornice);
            Box(0f, y + low - 0.05f, -iz, ix * 2f + 0.2f, 0.14f, 0.2f, Cornice, Cornice);
            Box(ix, y + low - 0.05f, 0f, 0.2f, 0.14f, iz * 2f, Cornice, Cornice);
            Box(-ix, y + low - 0.05f, 0f, 0.2f, 0.14f, iz * 2f, Cornice, Cornice);
            Box(0f, y + high - 0.06f, 0f, rx * 2f + 0.3f, 0.2f, rz * 2f + 0.3f, Accent, Accent);
        }

        /// <summary>A level deck over the highest room.</summary>
        private void Deck(float w, float d, float y) => Box(0f, y - 0.05f, 0f, w, 0.3f, d, Cornice, Foundation, bottom: true, collide: true);

        /// <summary>An onion dome, an open lantern, a small onion and a needle.</summary>
        private void OnionRoof(float w, float d, float y, float high)
        {
            Deck(w + 0.3f, d + 0.3f, y);
            float r = MathF.Min(w, d) * 0.5f, from = y + 0.25f, tall = high - 0.25f;
            (float R, float Y)[] bulb = [(0.86f, 0f), (0.86f, 0.06f), (0.97f, 0.11f), (1.02f, 0.18f), (0.98f, 0.25f), (0.84f, 0.32f), (0.62f, 0.38f), (0.44f, 0.43f), (0.38f, 0.46f)];
            (float R, float Y)[] little = [(0.44f, 0.60f), (0.46f, 0.62f), (0.36f, 0.64f), (0.42f, 0.68f), (0.36f, 0.73f), (0.2f, 0.78f), (0.08f, 0.85f), (0.03f, 1f)];
            Turned(bulb);
            Turned(little);
            // The lantern between them: posts that the sky is seen through.
            for (int i = 0; i < 8; i++)
            {
                var (sin, cos) = MathF.SinCos(MathF.Tau * (i + 0.5f) / 8f);
                float wide = MathF.Max(0.07f, r * 0.07f);
                Box(cos * r * 0.34f, from + tall * 0.44f, sin * r * 0.34f, wide, tall * 0.17f, wide, Belt);
            }
            Turned([(0.02f, 0.465f), (0.4f, 0.46f)], Cornice, Vector3.UnitY);
            Turned([(0.02f, 0.60f), (0.44f, 0.60f)], Cornice, -Vector3.UnitY);
            Needle(new(0f, from + tall * 0.97f, 0f), MathF.Min(1.4f, 0.4f + high * 0.06f));

            void Turned((float R, float Y)[] line, Strip? strip = null, Vector3? capNormal = null)
            {
                const int sides = 16;
                int first = Indices.Count;
                var s = strip ?? Roof;
                for (int k = 0; k + 1 < line.Length; k++)
                    for (int i = 0; i < sides; i++)
                    {
                        Vector3 At((float R, float Y) p, int n)
                        {
                            var (sin, cos) = MathF.SinCos(MathF.Tau * n / sides);
                            return new(cos * p.R * r, from + p.Y * tall, sin * p.R * r);
                        }
                        Vector3 a = At(line[k], i + 1), b = At(line[k], i), c = At(line[k + 1], i), e = At(line[k + 1], i + 1);
                        float u = MathF.Tau * r / sides / TileMeters;
                        int vertex = Verts.Count;
                        if (capNormal is { } cn) { Facing(a, b, c, e, cn, s); continue; }
                        Quad(a, b, c, e, (i + 1) * u, i * u, s);
                        // Round, not with an edge at every side.
                        for (int v = vertex; v < Verts.Count; v++)
                        {
                            var p = Verts[v];
                            var level = p.Normal with { X = p.Position.X, Z = p.Position.Z, Y = 0f };
                            if (level.LengthSquared() < 1e-8f) continue;
                            level = Vector3.Normalize(level) * MathF.Sqrt(MathF.Max(0f, 1f - p.Normal.Y * p.Normal.Y));
                            p.Normal = Vector3.Normalize(level + Vector3.UnitY * p.Normal.Y);
                            Verts[v] = p;
                        }
                    }
                MarkSolid(first);
            }
        }

        private void Battlements(float w, float d, float y, float high)
        {
            const float thick = 0.34f, wide = 0.62f;
            Deck(w + 0.3f, d + 0.3f, y);
            float from = y + 0.25f, low = high * 0.5f, x = w * 0.5f + 0.15f - thick * 0.5f, z = d * 0.5f + 0.15f - thick * 0.5f;
            Box(0f, from, z, x * 2f + thick, low, thick, Foundation, Foundation, collide: true);
            Box(0f, from, -z, x * 2f + thick, low, thick, Foundation, Foundation, collide: true);
            Box(x, from, 0f, thick, low, z * 2f - thick, Foundation, Foundation, collide: true);
            Box(-x, from, 0f, thick, low, z * 2f - thick, Foundation, Foundation, collide: true);
            void Row(Vector3 a, Vector3 b)
            {
                float length = (b - a).Length();
                int count = Math.Max(2, (int)MathF.Round(length / (wide * 2f)) + 1);
                for (int i = 0; i < count; i++)
                {
                    var at = Vector3.Lerp(a, b, (float)i / (count - 1));
                    bool along = MathF.Abs(b.X - a.X) > 0.1f;
                    Box(at.X, from + low, at.Z, along ? wide : thick, high - low, along ? thick : wide, Foundation, Foundation, collide: true);
                }
            }
            Row(new(-x + 0.14f, 0f, z), new(x - 0.14f, 0f, z));
            Row(new(-x + 0.14f, 0f, -z), new(x - 0.14f, 0f, -z));
            if (z > 1.4f) { Row(new(x, 0f, -z + 1.2f), new(x, 0f, z - 1.2f)); Row(new(-x, 0f, -z + 1.2f), new(-x, 0f, z - 1.2f)); }
        }

        /// <summary>A little tower on the roof, with a window to every side and a pointed roof.</summary>
        public void Belfry(float cx, float y, float cz, float wide, float high, float over, float peak, HouseTop top)
        {
            var (verts, boxes, doors, windows, stairs) = (Verts.Count, Colliders.Count, Doors.Count, Windows.Count, Stairs.Count);
            float t = 0.16f, h = wide * 0.5f, glass = MathF.Min(high * 0.55f, 2f), sill = y + high - glass - 0.35f;
            Opening[] window = [new Opening(0f, sill, wide * 0.5f, glass, IsDoor: false, top)];
            PiercedWall(new(0f, 0f, h - t * 0.5f), Vector3.UnitZ, 0f, wide, y, y + high, t, window, Wall, Window);
            PiercedWall(new(0f, 0f, -h + t * 0.5f), -Vector3.UnitZ, 180f, wide, y, y + high, t, window, Wall, Window);
            PiercedWall(new(h - t * 0.5f, 0f, 0f), Vector3.UnitX, 90f, wide - t * 2f, y, y + high, t, window, Wall, Window, extExtend: t);
            PiercedWall(new(-h + t * 0.5f, 0f, 0f), -Vector3.UnitX, 270f, wide - t * 2f, y, y + high, t, window, Wall, Window, extExtend: t);
            foreach (float x in new[] { -h, h })
                foreach (float z in new[] { -h, h }) Box(x, y, z, 0.16f, high, 0.16f, Belt);
            Box(0f, y + high - 0.06f, 0f, wide + 0.34f, 0.2f, wide + 0.34f, Cornice, Cornice, bottom: true);
            PyramidRoof(wide, wide, y + high, y + high + 0.12f, peak, over + 0.1f);
            Move(verts, boxes, doors, windows, stairs, p => p + new Vector3(cx, 0f, cz), n => n, 0f);
        }

        // -----------------------------------------------------------------------------------------------------
        // On the walls
        // -----------------------------------------------------------------------------------------------------

        /// <summary>A point on the outside of a wall.</summary>
        private static Vector3 OnWall(HouseFloor f, HouseSide side, float along, float y, float outside) =>
            Flat(HouseDesigns.Outward(side) * ((side is HouseSide.Front or HouseSide.Back ? f.Depth : f.Width) * 0.5f + outside) + HouseDesigns.Rightward(side) * along, y);

        /// <summary>Where the plaster came off: rows of real bricks with a ragged edge. Doors and windows keep their frames.</summary>
        public void BareBricks(HouseDesign d, HousePart p, float y)
        {
            const float tall = 0.105f, wide = 0.27f, joint = 0.018f;
            var f = d.Floors[p.Floor];
            Vector3 right = Flat(HouseDesigns.Rightward(p.Side)), outward = Flat(HouseDesigns.Outward(p.Side));
            float end = (p.Side is HouseSide.Front or HouseSide.Back ? f.Width : f.Depth) * 0.5f - 0.02f;
            var openings = d.Openings.Where(o => o.Floor == p.Floor && o.Side == p.Side).ToArray();
            uint seed = unchecked((uint)(int)(p.Along * 131f + p.Up * 977f + p.Floor * 7919f + (int)p.Side * 104729f)) | 1u;
            float Any() { seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5; return (seed & 0xFFFF) / 65535f; }
            int rows = Math.Max(2, (int)(p.Height / (tall + joint)));
            for (int row = 0; row < rows; row++)
            {
                float low = y + p.Up + row * (tall + joint), middle = low + tall * 0.5f, v = (row + 0.5f) / rows * 2f - 1f;
                // Each row ends somewhere else, and the highest and lowest are short.
                float half = p.Width * 0.5f * MathF.Sqrt(MathF.Max(0.12f, 1f - v * v * 0.85f));
                float from = MathF.Max(-end, p.Along - half * (0.75f + 0.4f * Any())), to = MathF.Min(end, p.Along + half * (0.75f + 0.4f * Any()));
                float start = float.NaN, last = 0f;
                void Mortar()
                {
                    // Non-overlapping mortar band per row ([low - joint/2, low + tall + joint/2]) eliminates horizontal z-fighting!
                    if (!float.IsNaN(start)) Facing(OnWall(f, p.Side, start, low - joint * 0.5f, 0.012f), OnWall(f, p.Side, last, low - joint * 0.5f, 0.012f), OnWall(f, p.Side, last, low + tall + joint * 0.5f, 0.012f), OnWall(f, p.Side, start, low + tall + joint * 0.5f, 0.012f), outward, Foundation);
                    start = float.NaN;
                }
                for (float at = MathF.Floor(from / (wide + joint)) * (wide + joint) + (row % 2) * 0.5f * wide; at < to; at += wide + joint)
                {
                    float a = MathF.Max(at, -end), b = MathF.Min(at + wide, end);
                    bool free = b - a > 0.06f && at + wide * 0.5f > from && at + wide * 0.5f < to
                        && !openings.Any(o => b > o.Along - o.Width * 0.5f - 0.2f && a < o.Along + o.Width * 0.5f + 0.2f && middle > y + o.Sill - 0.2f && middle < y + o.Sill + o.Height + 0.35f);
                    if (!free) { Mortar(); continue; }
                    if (float.IsNaN(start)) start = a;
                    last = b;
                    float thick = 0.03f + Any() * 0.035f;
                    Bricks = true;
                    // Emit only the 5 visible faces of each brick (skip hidden -out back face pressed against the wall)
                    Vector3 c = OnWall(f, p.Side, (a + b) * 0.5f, middle, thick * 0.5f);
                    Vector3 rx = right * ((b - a) * 0.5f), ry = Vector3.UnitY * (tall * 0.5f), rz = outward * (thick * 0.5f);
                    float uw = (b - a) / TileMeters, ud = thick / TileMeters;
                    Vector3 p000 = c - rx - ry - rz, p100 = c + rx - ry - rz, p110 = c + rx + ry - rz, p010 = c - rx + ry - rz;
                    Vector3 p001 = c - rx - ry + rz, p101 = c + rx - ry + rz, p111 = c + rx + ry + rz, p011 = c - rx + ry + rz;
                    Quad(p001, p101, p111, p011, 0f, uw, Wall); // +out
                    Quad(p101, p100, p110, p111, 0f, ud, Wall); // +right
                    Quad(p000, p001, p011, p010, 0f, ud, Wall); // -right
                    Quad(p011, p111, p110, p010, 0f, uw, Wall); // +Y
                    Quad(p000, p100, p101, p001, 0f, uw, Wall); // -Y
                    Bricks = false;
                }
                Mortar();
            }
        }

        /// <summary>A landing before a door upstairs and stone steps down from it, with a wall on each side that is open.</summary>
        public void StoneSteps(HouseSteps steps, float y)
        {
            const float deep = -1.6f, thick = 0.2f, wall = 0.85f;
            float top = y - 0.01f;
            var l = steps.Landing;
            // The landing is a box along the wall.
            Vector2 min = Vector2.Min(Vector2.Min(l[0], l[1]), Vector2.Min(l[2], l[3])), max = Vector2.Max(Vector2.Max(l[0], l[1]), Vector2.Max(l[2], l[3])), size = max - min, mid = (min + max) * 0.5f;
            Box(mid.X, deep, mid.Y, size.X, top - deep, size.Y, Wall, Foundation, collide: true);
            Box(mid.X, top - 0.14f, mid.Y, size.X + 0.08f, 0.145f, size.Y + 0.08f, Foundation, Foundation, bottom: true);

            var way = new List<Vector3>();
            int solid = Indices.Count;
            for (int i = 0; i < steps.Treads.Length; i++)
            {
                var (nr, nl, fr, fl) = steps.Treads[i];
                float at = top - steps.Drop * (i + 1);
                Vector3 ahead = Flat((fr + fl) - (nr + nl)), right = Flat(nr - nl);
                float riserBottom = i + 1 == steps.Treads.Length ? deep : at - steps.Drop;
                Facing(Flat(nr, at), Flat(nl, at), Flat(fl, at), Flat(fr, at), Vector3.UnitY, Foundation);
                Facing(Flat(fl, riserBottom), Flat(fr, riserBottom), Flat(fr, at), Flat(fl, at), ahead, Foundation);
                Facing(Flat(nr, deep), Flat(fr, deep), Flat(fr, at), Flat(nr, at), right, Wall);
                Facing(Flat(nl, deep), Flat(fl, deep), Flat(fl, at), Flat(nl, at), -right, Wall);
                way.Add(Flat((nr + nl + fr + fl) * 0.25f, at));
            }
            // The side walls. Identify the inner rail relative to the landing's outer corner l[2] so jettied overhangs >= 0.9 m never misclassify it!
            Vector2 along = Vector2.Normalize(l[3] - l[0]);
            foreach (bool onRight in new[] { true, false })
            {
                var line = steps.Treads.Select(t => onRight ? t.NearRight : t.NearLeft).Append(onRight ? steps.Treads[^1].FarRight : steps.Treads[^1].FarLeft).ToArray();
                bool near = Vector2.DistanceSquared(line[0], l[2]) > 0.04f;
                float upperWall = Vector2.Dot(line[0], along) - 0.1f;
                int first = near ? Array.FindIndex(line, p => Vector2.Dot(p, along) - upperWall > 0.75f) : 0;
                if (first < 0) continue;
                float High(int i) => top - steps.Drop * i;
                for (int i = first; i + 1 < line.Length; i++) Rail(line[i], line[i + 1], High(i), High(i + 1), i == first && near, i + 2 == line.Length);
                if (!near) Rail(l[3], line[0], top, top, true, false);
                if (near) continue;
                var post = line[^1];
                Box(post.X, deep, post.Y, 0.34f, High(line.Length - 1) + wall + 0.12f - deep, 0.34f, Wall, Foundation, collide: true);
                Box(post.X, High(line.Length - 1) + wall + 0.12f, post.Y, 0.44f, 0.1f, 0.44f, Foundation, Foundation, bottom: true);
            }
            Rail(l[0], l[3], top, top, false, true);
            MarkSolid(solid);
            way.Reverse();
            way.Add(Flat(mid, top));
            OutsideSteps.Add(way.ToArray());

            void Rail(Vector2 a, Vector2 b, float ya, float yb, bool openStart, bool openEnd)
            {
                if ((b - a).LengthSquared() < 1e-4f) return;
                Vector2 side = Vector2.Normalize(new Vector2(a.Y - b.Y, b.X - a.X)) * (thick * 0.5f);
                Vector3 s = Flat(side), up = Vector3.UnitY * wall, cap = Vector3.UnitY * 0.09f;
                Vector3 pa = Flat(a, ya), pb = Flat(b, yb), la = Flat(a, deep), lb = Flat(b, deep);
                Facing(la + s, lb + s, pb + s + up, pa + s + up, s, Wall);
                Facing(la - s, lb - s, pb - s + up, pa - s + up, -s, Wall);
                Vector3 o = s * 1.35f;
                Facing(pa - o + up + cap, pb - o + up + cap, pb + o + up + cap, pa + o + up + cap, Vector3.UnitY, Foundation);
                Facing(pa + o + up, pb + o + up, pb + o + up + cap, pa + o + up + cap, s, Foundation);
                Facing(pa - o + up, pb - o + up, pb - o + up + cap, pa - o + up + cap, -s, Foundation);
                if (openStart) Facing(la - s, la + s, pa + s + up + cap, pa - s + up + cap, pa - pb, Wall);
                if (openEnd) Facing(lb - s, lb + s, pb + s + up + cap, pb - s + up + cap, pb - pa, Wall);
            }
        }

        public void Balcony(HouseFloor f, HousePart p, float y)
        {
            Vector3 right = Flat(HouseDesigns.Rightward(p.Side)), outward = Flat(HouseDesigns.Outward(p.Side));
            float half = p.Width * 0.5f;
            OrientedBox(OnWall(f, p.Side, p.Along, y - 0.1f, p.Out * 0.5f), right, outward, p.Width, 0.18f, p.Out, Foundation, collide: true);
            int brackets = Math.Max(2, (int)(p.Width / 1.1f));
            for (int i = 0; i < brackets; i++)
            {
                float at = p.Along - half + 0.2f + (p.Width - 0.4f) * i / (brackets - 1);
                OrientedBox(OnWall(f, p.Side, at, y - 0.3f, p.Out * 0.36f), right, outward, 0.16f, 0.24f, p.Out * 0.72f, Belt);
                OrientedBox(OnWall(f, p.Side, at, y - 0.52f, p.Out * 0.18f), right, outward, 0.14f, 0.22f, p.Out * 0.36f, Belt);
            }
            void Rail(Vector3 a, Vector3 b, bool front)
            {
                var (middle, length) = ((a + b) * 0.5f, (b - a).Length());
                foreach (float high in new[] { 0.1f, 0.95f })
                    OrientedBox(middle + Vector3.UnitY * high, right, outward, front ? length + 0.06f : 0.06f, 0.06f, front ? 0.06f : length, Accent);
                int posts = Math.Max(2, (int)(length / 0.16f) + 1);
                for (int i = 0; i < posts; i++) OrientedBox(Vector3.Lerp(a, b, (float)i / (posts - 1)) + Vector3.UnitY * 0.52f, right, outward, 0.03f, 0.84f, 0.03f, Accent);
                Vector3 size = front ? right * length + outward * 0.06f : right * 0.06f + outward * length;
                Colliders.Add(new ColliderBox(middle + Vector3.UnitY * 0.5f, Vector3.Abs(size) + Vector3.UnitY));
            }
            Vector3 l0 = OnWall(f, p.Side, p.Along - half + 0.05f, y, 0.02f), l1 = OnWall(f, p.Side, p.Along - half + 0.05f, y, p.Out - 0.05f);
            Vector3 r0 = OnWall(f, p.Side, p.Along + half - 0.05f, y, 0.02f), r1 = OnWall(f, p.Side, p.Along + half - 0.05f, y, p.Out - 0.05f);
            Rail(l0, l1, false); Rail(r0, r1, false); Rail(l1, r1, true);
        }

        /// <summary>A big round clock. It is ten past ten.</summary>
        public void Clock(HouseFloor f, HousePart p, float y)
        {
            const int sides = 28;
            Vector3 right = Flat(HouseDesigns.Rightward(p.Side)), outward = Flat(HouseDesigns.Outward(p.Side)), middle = OnWall(f, p.Side, p.Along, y + p.Up, 0f);
            float r = p.Width * 0.5f;
            Vector3 Dir(float turns) => right * MathF.Sin(MathF.Tau * turns) + Vector3.UnitY * MathF.Cos(MathF.Tau * turns);
            Vector3 front = outward * 0.12f, rim = outward * 0.2f;
            for (int i = 0; i < sides; i++)
            {
                Vector3 a = Dir((float)i / sides), b = Dir((float)(i + 1) / sides);
                // The face, cream as the plaster inside is, and a carved ring around it.
                float V(Vector3 v) => (Window.V0 + Window.V1) * 0.5f - v.Y * (Window.V1 - Window.V0) * 0.45f;
                float U(Vector3 v) => Vector3.Dot(v, right) * r / TileMeters;
                Tri(middle + front, middle + front + b * r * 0.9f, middle + front + a * r * 0.9f, new(0f, V(Vector3.Zero)), new(U(b), V(b)), new(U(a), V(a)));
                Facing(middle + rim + a * r * 0.88f, middle + rim + b * r * 0.88f, middle + rim + b * r, middle + rim + a * r, outward, Cornice);
                Facing(middle + a * r, middle + b * r, middle + rim + b * r, middle + rim + a * r, a, Cornice);
                Facing(middle + front + a * r * 0.88f, middle + front + b * r * 0.88f, middle + rim + b * r * 0.88f, middle + rim + a * r * 0.88f, -a, Cornice);
            }
            void Hand(float turns, float from, float to, float wide, float over)
            {
                Vector3 d = Dir(turns), across = Vector3.Cross(outward, d);
                Bar(middle + outward * (0.13f + over) + d * r * (from + to) * 0.5f, across * r * wide, d * r * (to - from) * 0.5f, outward * 0.012f, Accent);
            }
            for (int i = 0; i < 12; i++) Hand(i / 12f, i % 3 == 0 ? 0.62f : 0.7f, 0.82f, i % 3 == 0 ? 0.035f : 0.018f, 0f);
            Hand(10.17f / 12f, -0.12f, 0.45f, 0.04f, 0.015f);
            Hand(10f / 60f, -0.15f, 0.72f, 0.026f, 0.03f);
            Hand(0f, -0.06f, 0.06f, 0.06f, 0.045f);
        }

        /// <summary>A pillar against a wall, wide at the ground and sloping up to it.</summary>
        public void Buttress(HouseFloor f, HousePart p)
        {
            const float deep = -1.2f;
            int first = Indices.Count;
            float a = p.Along - p.Width * 0.5f, b = p.Along + p.Width * 0.5f, high = FloorY + p.Up, low = FloorY + p.Up * 0.12f;
            Vector3 right = Flat(HouseDesigns.Rightward(p.Side)), outward = Flat(HouseDesigns.Outward(p.Side));
            Vector3 P(float along, float y, float outside) => OnWall(f, p.Side, along, y, outside);
            Facing(P(a, deep, p.Out), P(b, deep, p.Out), P(b, low, p.Out), P(a, low, p.Out), outward, Foundation);
            Facing(P(a, low, p.Out), P(b, low, p.Out), P(b, high - 0.3f, 0.3f), P(a, high - 0.3f, 0.3f), outward, Wall);
            Facing(P(a, high - 0.3f, 0.36f), P(b, high - 0.3f, 0.36f), P(b, high + 0.05f, -0.02f), P(a, high + 0.05f, -0.02f), outward + Vector3.UnitY, Foundation);
            foreach (var (at, seen) in new[] { (a, -right), (b, right) })
            {
                Facing(P(at, deep, 0f), P(at, deep, p.Out), P(at, low, p.Out), P(at, low, 0f), seen, Foundation);
                Facing(P(at, low, 0f), P(at, low, p.Out), P(at, high - 0.3f, 0.3f), P(at, high - 0.3f, 0f), seen, Wall);
                Facing(P(at, high - 0.3f, 0f), P(at, high - 0.3f, 0.3f), P(at, high, 0.03f), P(at, high, 0f), seen, Wall);
            }
            MarkSolid(first);
        }
    }
}
