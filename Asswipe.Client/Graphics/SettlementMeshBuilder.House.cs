using System.Numerics;
using Asswipe.Client.Graphics.Buffers;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes.Maps;
using static Asswipe.Client.Graphics.TrimSheetGenerator;

namespace Asswipe.Client.Graphics;

public static partial class SettlementMeshBuilder
{
    private const float DoorThick = 0.09f;

    /// <summary>
    /// Builds a hollow house that can be walked into. What can't be built of <paramref name="design"/> is left out or moved, see
    /// <see cref="HouseDesigns.Fitted"/>. <paramref name="version"/> is one of the ways it is crooked in.
    /// </summary>
    public static BuildingSpec BuildHouse(HouseDesign design, int version = 0)
    {
        var d = HouseDesigns.Fitted(design);
        var volumes = HouseDesigns.Volumes(d);
        var ways = HouseDesigns.Passages(d);
        var hulls = volumes.Count > 1 ? volumes.Select(v => HullOf(v, d.Plinth)).ToArray() : [];
        bool eight = volumes.Count > 1 || d.Parts.Any(p => p.Kind == HousePartKind.Bricks);
        var made = new List<BuildingSpec>();
        for (int i = 0; i < volumes.Count; i++)
        {
            var acc = BuildVolume(d, volumes, i, ways);
            if (volumes.Count > 1) acc.Join(volumes[i].At, hulls, i);
            if (eight) acc.UseSlots(SlotsOfAHouse * i, SlotsOfAHouse * volumes.Count);
            made.Add(Finish(acc, d.Shape.Straight ? null : new HouseBend(d, version, volumes, i)) with { Slots = eight ? SlotsOfAHouse * volumes.Count : UsualSlots });
        }
        if (made.Count == 1) return made[0];
        var bend = d.Shape.Straight ? null : new HouseBend(d, version, volumes, 0);
        var levels = HouseDesigns.Levels(d);
        return Together(made) with
        {
            Ways = ways.Select(w =>
            {
                Vector3 middle = new(w.At.X, levels[w.FromFloor].Floor, w.At.Y), out1 = new Vector3(HouseDesigns.Outward(w.Side).X, 0f, HouseDesigns.Outward(w.Side).Y) * 1.1f;
                return (bend?.Of(middle - out1) ?? middle - out1, bend?.Of(middle + out1) ?? middle + out1);
            }).ToArray()
        };
    }

    private static MeshAcc BuildVolume(HouseDesign whole, List<HouseVolume> volumes, int index, List<HousePassage> ways)
    {
        var (d, me, against) = volumes[index];
        var acc = new MeshAcc();
        var ground = d.Floors[0];
        // Solid stone foundation strictly below FloorY (anchors on curved hills, never fills the room!)
        acc.Box(0f, -3.0f, 0f, ground.Width + d.Plinth, 3.0f + FloorY, ground.Depth + d.Plinth, Foundation, Door, collide: true);

        foreach (var o in d.Openings)
            if (o is { Floor: 0, Kind: not HouseOpeningKind.Window } && o.Side != HouseSide.Front) acc.Landing(ground, o);

        IEnumerable<Opening> Ways(int floor, HouseSide side, float y)
        {
            foreach (var w in ways)
            {
                bool from = w.From == index && w.FromFloor == floor && w.Side == side, to = w.To == index && w.ToFloor == floor && HouseDesigns.Opposite(w.Side) == side;
                if (from || to) yield return new Opening(Vector2.Dot(w.At - me, HouseDesigns.Rightward(side)), y, w.Width, w.Height, true, HouseTop.Round, Open: true, Inside: true);
            }
        }

        float y = FloorY;
        for (int i = 0; i < d.Floors.Count; i++)
        {
            var f = d.Floors[i];
            float top = y + f.Height;
            var flight = f.Stairs is { } s ? new MeshAcc.Flight(s.X, s.Z, s.Width, s.Run) : (MeshAcc.Flight?)null;
            Opening[] In(HouseSide side) => d.Openings.Where(o => o.Floor == i && o.Side == side)
                .Select(o => new Opening(o.Along, y + o.Sill, o.Width, o.Height, o.Kind != HouseOpeningKind.Window, o.Top, o.Shutters, o.Kind == HouseOpeningKind.Archway)).Concat(Ways(i, side, y)).ToArray();
            acc.HollowStory(f.Width, f.Depth, y, f.Height, In(HouseSide.Front), In(HouseSide.Back), In(HouseSide.Right), In(HouseSide.Left), stairs: flight, timber: f.Timber);
            foreach (var p in d.Parts)
                if (p.Floor == i) AddPart(acc, d, p, y);
            if (f.Brackets > 0 || f.SideBrackets > 0) acc.CorbelRow(f.Width, f.Depth, top, f.Brackets, f.SideBrackets);
            if (flight is { } up)
            {
                var next = d.Floors[i + 1];
                acc.UpperFloor(next.Width, next.Depth, f.Width, top + next.Lift, up);
                acc.InteriorStairs(up, y, top + next.Lift);
                top += next.Lift;
            }
            y = top;
        }

        var (roof, last) = (d.Roof, d.Floors[^1]);
        acc.Box(0f, y + roof.MouldingLift, 0f, last.Width + roof.MouldingOver, roof.MouldingHeight, last.Depth + roof.MouldingOver, Cornice, Cornice);
        acc.Roofed(roof, last, y, against is { } side ? Lengthened(whole, d, me, side) : 0f, against);
        foreach (var p in d.Parts)
            if (p.Kind == HousePartKind.Chimney) acc.SteppedChimney(p.Along, y + p.Up, p.Forward, p.Height);
            else if (p.Kind == HousePartKind.Belfry) acc.Belfry(p.Along, y + p.Up, p.Forward, p.Width, p.Height, p.Out, p.Peak, p.Top);
        return acc;
    }

    private static void AddPart(MeshAcc acc, HouseDesign d, HousePart p, float y)
    {
        var f = d.Floors[p.Floor];
        switch (p.Kind)
        {
            case HousePartKind.Bricks: acc.BareBricks(d, p, y); break;
            case HousePartKind.Steps: acc.StoneSteps(HouseDesigns.StepsOf(d, p), y); break;
            case HousePartKind.Balcony: acc.Balcony(f, p, y); break;
            case HousePartKind.Clock: acc.Clock(f, p, y); break;
            case HousePartKind.Buttress: acc.Buttress(f, p); break;
            case HousePartKind.Porch: acc.ArchedPorchHood(p.Along, y + p.Up, f.Depth * 0.5f, p.Width, p.Out); break;
            case HousePartKind.Bay: acc.BayWindowOriel(p.Along, y + p.Up, f.Depth * 0.5f, p.Width, p.Height, p.Out); break;
            case HousePartKind.Sign:
                var outward = p.Side switch { HouseSide.Front => Vector3.UnitZ, HouseSide.Back => -Vector3.UnitZ, HouseSide.Right => Vector3.UnitX, _ => -Vector3.UnitX };
                var at = outward * (p.Side is HouseSide.Front or HouseSide.Back ? f.Depth : f.Width) * 0.5f + Vector3.Cross(Vector3.UnitY, outward) * p.Along;
                acc.HangingShopSign(at.X, y + p.Up, at.Z, outward);
                break;
            case HousePartKind.Turret:
                var below = d.Floors[p.Floor - 1];
                float x = f.Width * 0.5f - 0.15f, z = f.Depth * 0.5f - 0.15f;
                acc.CornerTurret(f.Width * 0.5f, f.Depth * 0.5f, x, z, p.Width, y + p.Up, p.Height, below.Width * 0.5f, below.Depth * 0.5f, p.Top);
                acc.ConicalTurret(x, y + p.Up + p.Height - 0.04f, z, p.Out, p.Peak);
                break;
        }
    }

    /// <summary>Makes the doors and panes that aren't the usual ones, and bends everything.</summary>
    private static BuildingSpec Finish(MeshAcc acc, HouseBend? bend)
    {
        Shape Placed((Vertex[] Vertices, uint[] Indices) made, Vector3 at, float yawDeg)
        {
            if (bend == null) return new Shape(made.Vertices, made.Indices);
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawDeg * (MathF.PI / 180f));
            return bend.Bend(made.Vertices, made.Indices, at, turn);
        }
        for (int i = 0; i < acc.Doors.Count; i++)
        {
            var o = acc.Doors[i];
            if (bend == null && o.Top != HouseTop.Round) continue;
            acc.Doors[i] = o with { HingeLocal = bend?.Of(o.HingeLocal) ?? o.HingeLocal, Leaf = Placed(BuildDoorMesh(o.Width, o.Height, DoorThick, o.Top), o.HingeLocal, o.YawDeg) };
        }
        for (int i = 0; i < acc.Windows.Count; i++)
        {
            var o = acc.Windows[i];
            if (bend == null && o.Top != HouseTop.Round) continue;
            acc.Windows[i] = o with { CenterLocal = bend?.Of(o.CenterLocal) ?? o.CenterLocal, Pane = Placed(BuildGlassPaneMesh(o.Width, o.Height, 0.04f, o.Top), o.CenterLocal, o.YawDeg) };
        }
        return bend == null ? acc.Spec() : bend.Bend(acc.Spec());
    }

    /// <summary>The top of a round opening, along the wall: its middle, half its width, its highest point, and where the curve begins.</summary>
    private readonly record struct Arch(float Mid, float Half, float Top, float Tall)
    {
        public const int Parts = 12;
        private float Rise => MathF.Min(Half, Tall * 0.45f);
        public float Spring => Top - Rise;
        /// <summary>Point <paramref name="i"/> of the curve, from the left, <paramref name="wider"/> outside of it.</summary>
        public Vector2 At(int i, float wider = 0f)
        {
            float a = MathF.PI * (1f - (float)i / Parts);
            return new(Mid + MathF.Cos(a) * (Half + wider), Spring + MathF.Sin(a) * (Rise + wider));
        }
    }

    private sealed partial class MeshAcc
    {
        public BuildingSpec Spec() => new(Verts.ToArray(), Indices.ToArray(), Colliders.ToArray(), Doors.ToArray(), Windows.ToArray(),
            Verts.Select(v => v.Position).ToArray(), Solid.ToArray(), Stairs.ToArray()) { OutsideSteps = OutsideSteps.ToArray() };

        /// <summary>A stone landing and a wide step outside a door that isn't at the street. They reach deep into the ground, so nobody steps out over an embankment.</summary>
        public void Landing(HouseFloor ground, HouseOpening door)
        {
            var outward = door.Side switch { HouseSide.Back => -Vector3.UnitZ, HouseSide.Right => Vector3.UnitX, _ => -Vector3.UnitX };
            float wall = (door.Side == HouseSide.Back ? ground.Depth : ground.Width) * 0.5f, wide = door.Width + 0.9f;
            void Stone(float from, float along, float high)
            {
                var at = outward * (wall + from) + Vector3.Cross(Vector3.UnitY, outward) * door.Along;
                var size = door.Side == HouseSide.Back ? new Vector2(wide, along) : new Vector2(along, wide);
                Box(at.X, -1.6f, at.Z, size.X, 1.6f + high, size.Y, Foundation, Foundation, collide: true);
            }
            Stone(0.72f, 1.48f, FloorY - 0.02f);
            Stone(1.56f, 0.42f, FloorY * 0.52f);
        }

        /// <summary>The wall over a round opening, and the underside of the arch.</summary>
        private void ArchedHead(Func<float, float, float, Vector3> pt, Arch arch, float yBottom, float yTop, float thickness, float length, Strip outside, Strip inside)
        {
            float hd = thickness * 0.5f;
            float V(Strip strip, float y) => strip.V1 - (strip.V1 - strip.V0) * Math.Clamp((y - yBottom) / MathF.Max(0.1f, yTop - yBottom), 0f, 1f);
            for (int i = 0; i < Arch.Parts; i++)
            {
                Vector2 a = arch.At(i), b = arch.At(i + 1);
                float ua = (a.X + length * 0.5f) / TileMeters, ub = (b.X + length * 0.5f) / TileMeters;
                QuadUV(pt(a.X, a.Y, hd), pt(b.X, b.Y, hd), pt(b.X, yTop, hd), pt(a.X, yTop, hd),
                    new(ua, V(outside, a.Y)), new(ub, V(outside, b.Y)), new(ub, V(outside, yTop)), new(ua, V(outside, yTop)));
                QuadUV(pt(b.X, b.Y, -hd), pt(a.X, a.Y, -hd), pt(a.X, yTop, -hd), pt(b.X, yTop, -hd),
                    new(ub, V(inside, b.Y)), new(ua, V(inside, a.Y)), new(ua, V(inside, yTop)), new(ub, V(inside, yTop)));
                Quad(pt(a.X, a.Y, -hd), pt(b.X, b.Y, -hd), pt(b.X, b.Y, hd), pt(a.X, a.Y, hd), ua, ub, Belt);
            }
        }

        /// <summary>A moulding around an arch, between two distances from the middle of the wall.</summary>
        private void ArchBand(Func<float, float, float, Vector3> pt, Arch arch, float wide, float from, float to, Strip strip)
        {
            for (int i = 0; i < Arch.Parts; i++)
            {
                Vector2 a = arch.At(i), b = arch.At(i + 1), c = arch.At(i + 1, wide), d = arch.At(i, wide);
                float u0 = i * 0.2f / TileMeters, u1 = (i + 1) * 0.2f / TileMeters;
                Quad(pt(a.X, a.Y, to), pt(b.X, b.Y, to), pt(c.X, c.Y, to), pt(d.X, d.Y, to), u0, u1, strip);
                Quad(pt(d.X, d.Y, to), pt(c.X, c.Y, to), pt(c.X, c.Y, from), pt(d.X, d.Y, from), u0, u1, strip);
                Quad(pt(a.X, a.Y, from), pt(b.X, b.Y, from), pt(b.X, b.Y, to), pt(a.X, a.Y, to), u0, u1, strip);
            }
        }

        /// <summary>Open wooden shutters beside a window, where the wall is long enough for them.</summary>
        private void Shutters(Func<float, float, float, Vector3> pt, Vector3 right, Vector3 outward, float o0, float o1, float y, float high, float face, float wallEnd)
        {
            float wide = MathF.Min(0.7f, (o1 - o0) * 0.5f);
            foreach (float s in new[] { o0 - 0.1f - wide * 0.5f, o1 + 0.1f + wide * 0.5f })
            {
                if (MathF.Abs(s) + wide * 0.5f > wallEnd - 0.05f) continue;
                OrientedBox(pt(s, y + high * 0.5f, face + 0.045f), right, outward, wide, high, 0.05f, Door);
                foreach (float at in new[] { 0.16f, 0.84f }) OrientedBox(pt(s, y + high * at, face + 0.075f), right, outward, wide - 0.06f, 0.09f, 0.03f, Belt);
            }
        }

        /// <summary>An upright plate with a round top, such as a door leaf or a pane of glass.</summary>
        public void RoundPlate(float x0, float x1, float y0, float y1, float thick, Strip face, Strip rim)
        {
            var arch = new Arch((x0 + x1) * 0.5f, (x1 - x0) * 0.5f, y1, y1 - y0);
            float t = thick * 0.5f;
            float U(float x) => IsGlass ? (x - x0) / (x1 - x0) : x / TileMeters;
            float V(float y) => face.V1 - (face.V1 - face.V0) * (y - y0) / (y1 - y0);
            for (int i = 0; i < Arch.Parts; i++)
            {
                Vector2 a = arch.At(i), b = arch.At(i + 1);
                QuadUV(new(a.X, y0, t), new(b.X, y0, t), new(b.X, b.Y, t), new(a.X, a.Y, t), new(U(a.X), V(y0)), new(U(b.X), V(y0)), new(U(b.X), V(b.Y)), new(U(a.X), V(a.Y)));
                QuadUV(new(b.X, y0, -t), new(a.X, y0, -t), new(a.X, a.Y, -t), new(b.X, b.Y, -t), new(U(b.X), V(y0)), new(U(a.X), V(y0)), new(U(a.X), V(a.Y)), new(U(b.X), V(b.Y)));
                Quad(new(a.X, a.Y, t), new(b.X, b.Y, t), new(b.X, b.Y, -t), new(a.X, a.Y, -t), 0f, 0.1f, rim);
            }
            Quad(new(x1, y0, t), new(x1, y0, -t), new(x1, arch.Spring, -t), new(x1, arch.Spring, t), 0f, 0.1f, rim);
            Quad(new(x0, y0, -t), new(x0, y0, t), new(x0, arch.Spring, t), new(x0, arch.Spring, -t), 0f, 0.1f, rim);
            Quad(new(x0, y0, -t), new(x1, y0, -t), new(x1, y0, t), new(x0, y0, t), 0f, 0.1f, rim);
        }
    }
}
