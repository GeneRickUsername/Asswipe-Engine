using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
using static Asswipe.Client.Graphics.TrimSheetGenerator;

namespace Asswipe.Client.Graphics;

/// <summary>Houses built against each other: nothing of one of them is left inside of another, so rooms stay open and roofs meet in valleys.</summary>
public static partial class SettlementMeshBuilder
{
    /// <summary>How far walls and roofs reach into another house (m): as deep as it is thick, and deep enough to close the seam when a roof sags.</summary>
    private const float Seam = 0.2f;

    /// <summary>The space inside a house: convex bodies, each the points that are under all of its planes, and its floors as boxes.</summary>
    private sealed record Hull(Plane[][] Bodies, (Vector3 Min, Vector3 Max)[] Floors, (Vector3 Min, Vector3 Max) Stone);

    private static Plane Under(Vector3 normal, Vector3 through)
    {
        normal = Vector3.Normalize(normal);
        return new Plane(normal, -Vector3.Dot(normal, through));
    }

    private static Plane[] BoxPlanes(Vector3 min, Vector3 max) =>
    [
        Under(Vector3.UnitX, max), Under(-Vector3.UnitX, min), Under(Vector3.UnitY, max), Under(-Vector3.UnitY, min), Under(Vector3.UnitZ, max), Under(-Vector3.UnitZ, min),
    ];

    private static Hull HullOf(in HouseVolume volume, float plinth)
    {
        var (d, at) = (volume.House, new Vector3(volume.At.X, 0f, volume.At.Y));
        var levels = HouseDesigns.Levels(d);
        var bodies = new List<Plane[]>();
        var floors = new List<(Vector3, Vector3)>();
        for (int i = 0; i < levels.Length; i++)
        {
            var f = d.Floors[i];
            float top = i + 1 < levels.Length ? levels[i + 1].Floor : levels[i].Top + (d.Roof.Kind is HouseRoofKind.Flat or HouseRoofKind.Onion ? -0.1f : d.Roof.Lift);
            Vector3 min = at + new Vector3(Seam - f.Width * 0.5f, levels[i].Floor - (i > 0 ? 0.01f : 0f), Seam - f.Depth * 0.5f), max = at + new Vector3(f.Width * 0.5f - Seam, top, f.Depth * 0.5f - Seam);
            bodies.Add(BoxPlanes(min, max));
            floors.Add((min, max));
        }
        if (RoofPlanes(d.Roof, d.Floors[^1], levels[^1].Top + d.Roof.Lift, Seam) is { } roof)
            bodies.Add(roof.Select(p => new Plane(p.Normal, p.D - Vector3.Dot(p.Normal, at))).ToArray());
        var ground = new Vector3(d.Floors[0].Width + plinth, 0f, d.Floors[0].Depth + plinth) * 0.5f;
        return new Hull(bodies.ToArray(), floors.ToArray(), (at - ground - Vector3.UnitY * 4f, at + ground + Vector3.UnitY * (FloorY + 0.005f)));
    }

    /// <summary>The planes of a roof, <paramref name="within"/> under its tiles, or none if there is no room in it.</summary>
    private static List<Plane>? RoofPlanes(HouseRoof roof, HouseFloor top, float y, float within)
    {
        if (roof.Kind is HouseRoofKind.Flat or HouseRoofKind.Onion) return null;
        float hx = (roof.Turned ? top.Depth : top.Width) * 0.5f + roof.Overhang, hz = (roof.Turned ? top.Width : top.Depth) * 0.5f + roof.Overhang, high = roof.Height;
        var planes = new List<Plane> { Under(-Vector3.UnitY, new(0f, y, 0f)) };
        void Slope(float over, float reach, float from, float up, bool ends)
        {
            foreach (float side in new[] { 1f, -1f })
                planes.Add(ends ? Under(new(side * up, over, 0f), new(side * reach, from, 0f)) : Under(new(0f, over, side * up), new(0f, from, side * reach)));
        }
        switch (roof.Kind)
        {
            case HouseRoofKind.Gable:
                Slope(hz, hz, y, high, false);
                Slope(0f, hx - roof.Overhang, y, 1f, true);
                break;
            case HouseRoofKind.Hip:
                Slope(hz, hz, y, high, false);
                Slope(hx - RidgeHalf(hx, hz), hx, y, high, true);
                break;
            case HouseRoofKind.Pyramid:
                Slope(hz, hz, y, high, false);
                Slope(hx, hx, y, high, true);
                break;
            case HouseRoofKind.Mansard:
                float low = high * MansardBreak, step = MansardStep(hx, hz), ridge = MathF.Min(hx, hz) - step;
                Slope(step, hz, y, low, false);
                Slope(step, hx, y, low, true);
                Slope(ridge, hz - step, y + low, high - low, false);
                Slope(ridge, hx - step, y + low, high - low, true);
                break;
        }
        for (int i = 0; i < planes.Count; i++)
        {
            var p = planes[i];
            var n = roof.Turned ? new Vector3(p.Normal.Z, p.Normal.Y, -p.Normal.X) : p.Normal;
            planes[i] = new Plane(n, p.D + within);
        }
        return planes;
    }

    private static float RidgeHalf(float halfWidth, float halfDepth) => MathF.Max(0.5f, halfWidth - halfDepth * 0.55f);

    /// <summary>How much longer a gable roof of a wing is, so that it ends inside the roof of the main house and not at its wall.</summary>
    private static float Lengthened(HouseDesign main, HouseDesign wing, Vector2 at, HouseSide side)
    {
        bool across = side is HouseSide.Front or HouseSide.Back;
        if (wing.Roof.Kind != HouseRoofKind.Gable || wing.Roof.Turned != across || main.Roof.Kind is HouseRoofKind.Flat or HouseRoofKind.Onion) return 0f;
        var (top, mine) = (main.Floors[^1], wing.Floors[^1]);
        float ridge = HouseDesigns.Levels(wing)[^1].Top + wing.Roof.Lift + wing.Roof.Height, other = HouseDesigns.Levels(main)[^1].Top + main.Roof.Lift + main.Roof.Height;
        float half = (across ? mine.Width : mine.Depth) * 0.5f + wing.Roof.Overhang, room = (across ? top.Width : top.Depth) * 0.5f, off = MathF.Abs(across ? at.X : at.Y);
        return ridge < other - 0.1f && off + half < room + main.Roof.Overhang ? (across ? top.Depth : top.Width) * 0.5f : 0f;
    }

    private static BuildingSpec Together(List<BuildingSpec> parts)
    {
        var (vertices, indices, points, solid) = (new List<Vertex>(), new List<uint>(), new List<Vector3>(), new List<uint>());
        foreach (var p in parts)
        {
            uint first = (uint)vertices.Count, hard = (uint)points.Count;
            vertices.AddRange(p.Vertices);
            indices.AddRange(p.Indices.Select(i => i + first));
            points.AddRange(p.SolidVertices);
            solid.AddRange(p.SolidIndices.Select(i => i + hard));
        }
        return parts[0] with
        {
            Vertices = vertices.ToArray(), Indices = indices.ToArray(), SolidVertices = points.ToArray(), SolidIndices = solid.ToArray(),
            Colliders = parts.SelectMany(p => p.Colliders).ToArray(), Doors = parts.SelectMany(p => p.Doors).ToArray(), Windows = parts.SelectMany(p => p.Windows).ToArray(),
            Stairs = parts.SelectMany(p => p.Stairs).ToArray(), OutsideSteps = parts.SelectMany(p => p.OutsideSteps).ToArray(),
        };
    }

    private sealed partial class MeshAcc
    {
        /// <summary>Gives every triangle its slot among those of the whole building.</summary>
        public void UseSlots(int first, int all)
        {
            for (int i = 0; i < Verts.Count; i++)
            {
                var v = Verts[i];
                v.UV1 = Vertex.SlotUv(first + (int)(v.UV1.X * UsualSlots), all) with { Y = v.UV1.Y };
                Verts[i] = v;
            }
        }

        /// <summary>Moves everything to where it stands in its building, and takes away what is inside of the other houses there.</summary>
        public void Join(Vector2 at, Hull[] hulls, int index)
        {
            var by = new Vector3(at.X, 0f, at.Y);
            Move(0, 0, 0, 0, 0, p => p + by, v => v, 0f);
            for (int i = 0; i < OutsideSteps.Count; i++) OutsideSteps[i] = OutsideSteps[i].Select(p => p + by).ToArray();

            for (int i = 0; i < hulls.Length; i++)
            {
                if (i == index) continue;
                foreach (var body in hulls[i].Bodies) { TakeAway(Indices, body); TakeAway(Solid, body); }
                // Where two foundations lie in each other only the first is drawn.
                if (i < index) TakeAway(Indices, BoxPlanes(hulls[i].Stone.Min, hulls[i].Stone.Max));
                foreach (var (min, max) in hulls[i].Floors)
                    for (int c = Colliders.Count - 1; c >= 0; c--)
                    {
                        if (Colliders[c].Yaw != 0f || Colliders[c].Center.Y < 0f) continue;
                        var box = Colliders[c];
                        Colliders.RemoveAt(c);
                        Around(box, min, max);
                    }
                bool Within(Vector3 p) => hulls[i].Bodies.Any(b => b.All(plane => Plane.DotCoordinate(plane, p) < 0f));
                Windows.RemoveAll(w => Within(w.CenterLocal));
                Doors.RemoveAll(o => Within(o.HingeLocal + Vector3.UnitY));
            }
        }

        /// <summary>Moves and turns what was added since the given counts.</summary>
        private void Move(int verts, int boxes, int doors, int windows, int stairs, Func<Vector3, Vector3> to, Func<Vector3, Vector3> normal, float yaw)
        {
            for (int i = verts; i < Verts.Count; i++)
            {
                var v = Verts[i];
                (v.Position, v.Normal) = (to(v.Position), normal(v.Normal));
                Verts[i] = v;
            }
            for (int i = boxes; i < Colliders.Count; i++) Colliders[i] = Colliders[i] with { Center = to(Colliders[i].Center), Yaw = Colliders[i].Yaw + yaw };
            for (int i = doors; i < Doors.Count; i++) Doors[i] = Doors[i] with { HingeLocal = to(Doors[i].HingeLocal), YawDeg = Doors[i].YawDeg + yaw * (180f / MathF.PI) };
            for (int i = windows; i < Windows.Count; i++) Windows[i] = Windows[i] with { CenterLocal = to(Windows[i].CenterLocal), YawDeg = Windows[i].YawDeg + yaw * (180f / MathF.PI) };
            for (int i = stairs; i < Stairs.Count; i++) Stairs[i] = new(to(Stairs[i].Foot), to(Stairs[i].Head));
        }

        /// <summary>Adds what is left of a box around another one.</summary>
        private void Around(ColliderBox box, Vector3 min, Vector3 max)
        {
            Vector3 a = box.Center - box.Size * 0.5f, b = box.Center + box.Size * 0.5f;
            if (a.X >= max.X || b.X <= min.X || a.Y >= max.Y || b.Y <= min.Y || a.Z >= max.Z || b.Z <= min.Z) { Colliders.Add(box); return; }
            void Left(Vector3 from, Vector3 to)
            {
                if (to.X - from.X > 0.02f && to.Y - from.Y > 0.02f && to.Z - from.Z > 0.02f) Colliders.Add(new ColliderBox((from + to) * 0.5f, to - from));
            }
            Left(a, b with { X = min.X });
            Left(a with { X = max.X }, b);
            (a.X, b.X) = (MathF.Max(a.X, min.X), MathF.Min(b.X, max.X));
            Left(a, b with { Z = min.Z });
            Left(a with { Z = max.Z }, b);
            (a.Z, b.Z) = (MathF.Max(a.Z, min.Z), MathF.Min(b.Z, max.Z));
            Left(a, b with { Y = min.Y });
            Left(a with { Y = max.Y }, b);
        }

        /// <summary>Cuts off what of these triangles is inside a convex body.</summary>
        private void TakeAway(List<uint> triangles, Plane[] body)
        {
            var kept = new List<uint>(triangles.Count);
            var (inside, next, outside) = (new List<Vertex>(), new List<Vertex>(), new List<Vertex>());
            var pieces = new List<Vertex[]>();
            for (int t = 0; t < triangles.Count; t += 3)
            {
                Vertex a = Verts[(int)triangles[t]], b = Verts[(int)triangles[t + 1]], c = Verts[(int)triangles[t + 2]];
                bool apart = false;
                foreach (var plane in body)
                    if (apart |= Plane.DotCoordinate(plane, a.Position) > -1e-4f && Plane.DotCoordinate(plane, b.Position) > -1e-4f && Plane.DotCoordinate(plane, c.Position) > -1e-4f) break;
                inside.Clear(); pieces.Clear();
                if (!apart) inside.AddRange([a, b, c]);
                foreach (var plane in body)
                {
                    if (inside.Count < 3) break;
                    next.Clear(); outside.Clear();
                    for (int i = 0; i < inside.Count; i++)
                    {
                        Vertex p = inside[i], q = inside[(i + 1) % inside.Count];
                        float dp = Plane.DotCoordinate(plane, p.Position), dq = Plane.DotCoordinate(plane, q.Position);
                        if (dp <= 0f) next.Add(p);
                        if (dp >= 0f) outside.Add(p);
                        if (dp * dq >= 0f) continue;
                        var m = Between(p, q, dp / (dp - dq));
                        next.Add(m); outside.Add(m);
                    }
                    if (Area(outside) > 1e-6f) pieces.Add(outside.ToArray());
                    (inside, next) = (next, inside);
                }
                if (apart || inside.Count < 3 || Area(inside) < 1e-6f) { kept.AddRange([triangles[t], triangles[t + 1], triangles[t + 2]]); continue; }
                foreach (var piece in pieces)
                {
                    uint first = (uint)Verts.Count;
                    Verts.AddRange(piece);
                    for (uint i = 2; i < piece.Length; i++) kept.AddRange([first, first + i - 1, first + i]);
                }
            }
            triangles.Clear();
            triangles.AddRange(kept);

            static float Area(List<Vertex> polygon)
            {
                var sum = Vector3.Zero;
                for (int i = 2; i < polygon.Count; i++) sum += Vector3.Cross(polygon[i - 1].Position - polygon[0].Position, polygon[i].Position - polygon[0].Position);
                return sum.Length() * 0.5f;
            }
        }

        private static Vertex Between(Vertex p, in Vertex q, float t)
        {
            p.Position = Vector3.Lerp(p.Position, q.Position, t);
            p.UV = Vector2.Lerp(p.UV, q.UV, t);
            p.UV2 = Vector2.Lerp(p.UV2, q.UV2, t);
            p.Color = Vector4.Lerp(p.Color, q.Color, t);
            return p;
        }
    }
}
