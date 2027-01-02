using System.Numerics;
using Asswipe.Shared.Editor;
using Asswipe.Shared.Prototypes.Maps;

namespace Asswipe.Shared.Maps;

/// <summary>A house of a building, with the middle of its ground floor at <paramref name="At"/>. The first of a building is the main one.</summary>
public readonly record struct HouseVolume(HouseDesign House, Vector2 At, HouseSide? Against = null);

/// <summary>An open way from one volume of a building into another, on a floor of each.</summary>
/// <param name="At">Its middle, on the ground plan.</param>
public readonly record struct HousePassage(int From, int FromFloor, HouseSide Side, int To, int ToFloor, Vector2 At, float Width, float Height);

/// <summary>Steps down from a door: the corners of each, from the landing to the ground.</summary>
/// <param name="Treads">Right and left corners where a step begins, and where it ends, going down.</param>
public sealed record HouseSteps(Vector2[] Landing, (Vector2 NearRight, Vector2 NearLeft, Vector2 FarRight, Vector2 FarLeft)[] Treads, float Drop);

/// <summary>What buildings of more than one house need: where each stands, what one covers of another, and the ways between them.</summary>
public static partial class HouseDesigns
{
    /// <summary>Height of the ground floor over the ground (m).</summary>
    public const float FloorY = 0.24f;
    private const float Ground = 0.08f, Tread = 0.30f;

    public static Vector2 Outward(HouseSide side) => side switch { HouseSide.Front => Vector2.UnitY, HouseSide.Back => -Vector2.UnitY, HouseSide.Right => Vector2.UnitX, _ => -Vector2.UnitX };
    /// <summary>To the right along a wall, as seen from outside.</summary>
    public static Vector2 Rightward(HouseSide side) => side switch { HouseSide.Front => Vector2.UnitX, HouseSide.Back => -Vector2.UnitX, HouseSide.Right => -Vector2.UnitY, _ => Vector2.UnitY };
    public static HouseSide Opposite(HouseSide side) => side switch { HouseSide.Front => HouseSide.Back, HouseSide.Back => HouseSide.Front, HouseSide.Right => HouseSide.Left, _ => HouseSide.Right };

    private static Vector2 Half(HouseFloor f) => new(f.Width * 0.5f, f.Depth * 0.5f);
    private static float Reach(HouseFloor f, HouseSide side) => side is HouseSide.Front or HouseSide.Back ? f.Depth * 0.5f : f.Width * 0.5f;
    private static Vector2 OnWall(HouseFloor f, HouseSide side, float along, float outside = 0f) => Outward(side) * (Reach(f, side) + outside) + Rightward(side) * along;

    /// <summary>Where the floorboards of every floor are, and where its walls end.</summary>
    public static (float Floor, float Top)[] Levels(HouseDesign d)
    {
        var levels = new (float, float)[d.Floors.Count];
        float y = FloorY;
        for (int i = 0; i < levels.Length; i++)
        {
            if (i > 0) y += d.Floors[i].Lift;
            levels[i] = (y, y + d.Floors[i].Height);
            y += d.Floors[i].Height;
        }
        return levels;
    }

    /// <summary>The houses that a fitted building is made of.</summary>
    public static List<HouseVolume> Volumes(HouseDesign fitted)
    {
        var all = new List<HouseVolume> { new(fitted, Vector2.Zero) };
        foreach (var w in fitted.Wings) all.Add(new(w.House, OnWall(fitted.Floors[0], w.Side, w.Along, Reach(w.House.Floors[0], w.Side)), w.Side));
        return all;
    }

    private static void FitWings(HouseDesign d)
    {
        if (d.Wings.Count > MostWings) d.Wings.RemoveRange(MostWings, d.Wings.Count - MostWings);
        foreach (var w in d.Wings)
        {
            (w.House.Wings, w.House.Shape, w.House.Plinth) = ([], new HouseShape(), d.Plinth);
            FitAlone(w.House, front: false);
            var (main, wing) = (d.Floors[0], w.House.Floors[0]);
            bool across = w.Side is HouseSide.Front or HouseSide.Back;
            float most = ((across ? main.Width + wing.Width : main.Depth + wing.Depth) * 0.5f) - 2f;
            w.Along = Within(w.Along, -most, most);
            w.Passage = w.Passage <= 0f ? 0f : Within(w.Passage, 1.1f, 4f);
        }

        // Relocate wings on the same side whose ground footprints overlap an earlier wing onto a free side
        // (prevents coplanar z-fighting & duplicate doors/windows while preserving every wing's floors/stairs).
        HouseSide[] sideOrder = [HouseSide.Right, HouseSide.Left, HouseSide.Back, HouseSide.Front];
        for (int wi = 1; wi < d.Wings.Count; wi++)
        {
            var w = d.Wings[wi];
            bool OverlapsAny(HouseSide side, float along)
            {
                bool ac = side is HouseSide.Front or HouseSide.Back;
                float spanW = ac ? w.House.Floors[0].Width : w.House.Floors[0].Depth;
                for (int pj = 0; pj < wi; pj++)
                {
                    var p = d.Wings[pj];
                    if (p.Side != side) continue;
                    float spanP = ac ? p.House.Floors[0].Width : p.House.Floors[0].Depth;
                    if (MathF.Abs(along - p.Along) < (spanW + spanP) * 0.5f - 0.1f) return true;
                }
                return false;
            }
            if (!OverlapsAny(w.Side, w.Along)) continue;
            foreach (var candSide in sideOrder)
            {
                if (OverlapsAny(candSide, 0f)) continue;
                w.Side = candSide;
                w.Along = 0f;
                break;
            }
        }

        var all = Volumes(d);
        for (int i = 0; i < all.Count; i++)
        {
            var (h, me) = (all[i].House, i);
            var levels = Levels(h);
            bool Covered(int floor, HouseSide side, float along, float half, float outside, float y)
            {
                for (float at = -half; at <= half + 0.01f; at += MathF.Max(0.2f, half * 0.5f))
                    if (Inside(all, me, all[me].At + OnWall(h.Floors[floor], side, along + at, outside), y)) return true;
                return false;
            }
            bool Hidden(HouseOpening o) => Covered(o.Floor, o.Side, o.Along, o.Width * 0.5f + 0.15f, 0.2f, levels[o.Floor].Floor + o.Sill + 0.05f)
                || Covered(o.Floor, o.Side, o.Along, o.Width * 0.5f + 0.15f, 0.2f, levels[o.Floor].Floor + o.Sill + o.Height);
            h.Parts.RemoveAll(p => p.Kind switch
            {
                HousePartKind.Turret => all.Count > 1 && Inside(all, me, all[me].At + Half(h.Floors[p.Floor]) + new Vector2(0.4f), levels[p.Floor].Floor + 1f),
                HousePartKind.Chimney or HousePartKind.Belfry => Inside(all, me, all[me].At + new Vector2(p.Along, p.Forward), levels[^1].Top + p.Up + 0.5f),
                HousePartKind.Steps => StepsOf(h, p) is var s && s.Treads.SelectMany(t => new[] { t.FarLeft, t.FarRight }).Concat(s.Landing).Any(c => Inside(all, me, all[me].At + c, 1f)),
                HousePartKind.Porch or HousePartKind.Bay => Covered(p.Floor, HouseSide.Front, p.Along, p.Width * 0.5f, 0.3f, levels[p.Floor].Floor + p.Up),
                HousePartKind.Buttress => Covered(0, p.Side, p.Along, p.Width * 0.5f, 0.2f, 1f),
                _ => Covered(p.Floor, p.Side, p.Along, p.Width * 0.5f, 0.3f, levels[p.Floor].Floor + p.Up),
            });
            foreach (var o in h.Openings)
                if (o.Kind != HouseOpeningKind.Window && o.Floor > 0 && !h.Parts.Any(p => OutsideOf(p, o))) (o.Kind, o.Sill, o.Height) = (HouseOpeningKind.Window, 0.6f, MathF.Min(o.Height, 1.6f));
            h.Openings.RemoveAll(Hidden);
            // The steps of a house stand before its lower windows.
            foreach (var p in h.Parts.Where(p => p.Kind == HousePartKind.Steps)) h.Openings.RemoveAll(o => Behind(h, p, o));
        }

        // Everyone gets in: through the front, and from there or from outside into every wing.
        var ways = Passages(d);
        if (!d.Openings.Any(o => o is { Floor: 0, Side: HouseSide.Front, Kind: HouseOpeningKind.Door }) && !AddDoor(all, 0, [HouseSide.Front]))
        {
            int front = d.Wings.FindIndex(w => w.Side == HouseSide.Front && ways.Any(p => p.FromFloor == 0 && p.To == d.Wings.IndexOf(w) + 1));
            if (front < 0 || !HasDoor(d.Wings[front].House) && !AddDoor(all, front + 1, [HouseSide.Front, HouseSide.Right, HouseSide.Left])) AddDoor(all, 0, [HouseSide.Right, HouseSide.Left, HouseSide.Back]);
        }
        for (int i = 1; i < all.Count; i++)
            if (!HasDoor(all[i].House) && !ways.Any(p => p.To == i && p.ToFloor == 0)) AddDoor(all, i, [HouseSide.Front, HouseSide.Right, HouseSide.Left, HouseSide.Back]);
    }

    private static bool HasDoor(HouseDesign h) => h.Openings.Any(o => o.Floor == 0 && o.Kind != HouseOpeningKind.Window);

    /// <summary>Puts a door on the ground floor of a volume, where nothing stands before it. It takes the place of windows.</summary>
    private static bool AddDoor(List<HouseVolume> all, int index, HouseSide[] sides)
    {
        var h = all[index].House;
        foreach (var side in sides)
        {
            float half = WallLength(h.Floors[0], side) * 0.5f - 0.95f;
            for (float off = 0f; off <= half; off += 0.2f)
                foreach (float along in new[] { off, -off })
                {
                    bool free = true;
                    foreach (float at in new[] { -0.8f, 0f, 0.8f })
                        foreach (float outside in new[] { 0.2f, 1.2f })
                            free &= !Inside(all, index, all[index].At + OnWall(h.Floors[0], side, along + at, outside), 1f);
                    var door = NewOpening(HouseOpeningKind.Door);
                    (door.Side, door.Along) = (side, along);
                    if (!free || h.Parts.Any(p => p.Kind == HousePartKind.Steps && Behind(h, p, door))) continue;
                    FitOpening(h.Floors[0], door);
                    h.Openings.RemoveAll(o => o.Floor == 0 && o.Side == side && MathF.Abs(o.Along - along) < (o.Width + door.Width) * 0.5f + BesideOpening);
                    h.Openings.Insert(0, door);
                    return true;
                }
        }
        return false;
    }

    /// <summary>Whether a point is within the walls of another volume than <paramref name="but"/>.</summary>
    private static bool Inside(List<HouseVolume> all, int but, Vector2 at, float y)
    {
        for (int i = 0; i < all.Count; i++)
        {
            if (i == but) continue;
            var levels = Levels(all[i].House);
            if (y > levels[^1].Top) continue;
            int floor = 0;
            while (floor + 1 < levels.Length && y > levels[floor].Top) floor++;
            Vector2 half = Half(all[i].House.Floors[floor]), off = at - all[i].At;
            if (MathF.Abs(off.X) < half.X && MathF.Abs(off.Y) < half.Y) return true;
        }
        return false;
    }

    /// <summary>The open ways from the main house into the wings of a fitted building. They keep clear of stairs.</summary>
    public static List<HousePassage> Passages(HouseDesign fitted)
    {
        var made = new List<HousePassage>();
        var all = Volumes(fitted);
        var main = Levels(fitted);
        for (int w = 0; w < fitted.Wings.Count; w++)
        {
            var wing = fitted.Wings[w];
            if (wing.Passage <= 0f) continue;
            var (to, side) = (all[w + 1], wing.Side);
            var levels = Levels(to.House);
            for (int i = 0; i < main.Length; i++)
                for (int j = 0; j < levels.Length; j++)
                {
                    if (MathF.Abs(main[i].Floor - levels[j].Floor) > 0.05f) continue;
                    var (a, b) = (fitted.Floors[i], to.House.Floors[j]);
                    Vector2 right = Rightward(side);
                    float mid = Vector2.Dot(to.At, right), halfA = WallLength(a, side) * 0.5f - 0.25f, halfB = WallLength(b, side) * 0.5f - 0.25f;
                    float low = MathF.Max(-halfA, mid - halfB), high = MathF.Min(halfA, mid + halfB), width = MathF.Min(wing.Passage, high - low);
                    if (width < 1f) continue;
                    float height = MathF.Min(2.4f, MathF.Min(a.Height, b.Height) - 0.2f);
                    float middle = (low + high) * 0.5f;
                    for (float off = 0f; off <= (high - low - width) * 0.5f + 0.01f; off += 0.1f)
                    {
                        float? found = null;
                        foreach (float at in new[] { middle + off, middle - off })
                        {
                            var point = right * at;
                            bool overlapsOther = made.Any(m => m.FromFloor == i && m.Side == side
                                && MathF.Abs(at - Vector2.Dot(m.At, right)) < (width + m.Width) * 0.5f + BesideOpening);
                            if (overlapsOther) continue;
                            if (!OnStairs(fitted, i, point + Outward(side) * Reach(a, side), side, width) && !OnStairs(to.House, j, point + Outward(side) * Vector2.Dot(to.At, Outward(side)) - to.At - Outward(side) * Reach(b, side), Opposite(side), width)) { found = at; break; }
                        }
                        if (found is not { } along) continue;
                        made.Add(new(0, i, side, w + 1, j, right * along + Outward(side) * Reach(fitted.Floors[0], side), width, height));
                        break;
                    }
                }
        }
        return made;
    }

    /// <summary>Whether stairs, or the hole over them, are right behind a place on a wall.</summary>
    private static bool OnStairs(HouseDesign h, int floor, Vector2 at, HouseSide side, float width)
    {
        Vector2 inward = -Outward(side), along = Rightward(side), a = at - along * width * 0.5f, b = at + along * width * 0.5f + inward * (WallThick + 0.9f);
        Vector2 min = Vector2.Min(a, b), max = Vector2.Max(a, b);
        foreach (int f in new[] { floor, floor - 1 })
        {
            if (f < 0 || h.Floors[f].Stairs is not { } s) continue;
            float half = s.Width * 0.5f + StairMargin;
            if (min.X < s.X + half && max.X > s.X - half && min.Y < s.Z + s.Run && max.Y > s.Z) return true;
        }
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Steps and balconies
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>Whether a door upstairs opens onto this part.</summary>
    public static bool OutsideOf(HousePart p, HouseOpening o) =>
        p.Kind is HousePartKind.Steps or HousePartKind.Balcony && p.Floor == o.Floor && p.Side == o.Side && MathF.Abs(p.Along - o.Along) < (p.Kind == HousePartKind.Steps ? 0.3f : MathF.Max(0.3f, (p.Width - o.Width) * 0.5f));

    /// <summary>Gives steps and balconies the door that they are for. Steps go to where it is.</summary>
    private static bool LeadsToDoor(HouseDesign d, HousePart p)
    {
        if (d.Floors.Count < 2) return false;
        p.Floor = Math.Clamp(p.Floor, 1, d.Floors.Count - 1);
        var f = d.Floors[p.Floor];
        float half = WallLength(f, p.Side) * 0.5f - 0.95f;
        p.Along = Within(p.Along, -half, half);
        if (d.Openings.Find(o => o.Kind != HouseOpeningKind.Window && OutsideOf(p, o)) is { } there)
        {
            FitOpening(f, there);
            if (p.Kind == HousePartKind.Steps) p.Along = there.Along;
            return true;
        }
        var door = NewOpening(HouseOpeningKind.Door);
        (door.Floor, door.Side, door.Along) = (p.Floor, p.Side, p.Along);
        FitOpening(f, door);
        if (p.Kind == HousePartKind.Steps) p.Along = door.Along;
        d.Openings.Insert(0, door);
        return true;
    }

    /// <summary>The ground plan of outside steps, from the middle of the house.</summary>
    public static HouseSteps StepsOf(HouseDesign d, HousePart p)
    {
        var f = d.Floors[p.Floor];
        float rise = Levels(d)[p.Floor].Floor - Ground, wide = p.Width;
        int count = (int)MathF.Ceiling(rise / HighestStep);
        float length = (count - 1) * Tread, turn = p.Curve * MathF.PI / 180f, half = 0.95f;
        Vector2 outward = Outward(p.Side), down = Rightward(p.Side) * (p.ToLeft ? -1f : 1f);
        // The landing goes back to the lowest wall, whatever the floor sticks out over it.
        float back = Reach(d.Floors[0], p.Side) - Reach(f, p.Side) - 0.02f;
        var door = OnWall(f, p.Side, p.Along);
        Vector2[] landing = [door - down * half + outward * back, door + down * half + outward * back, door + down * half + outward * (wide + 0.1f), door - down * half + outward * (wide + 0.1f)];
        var start = door + down * half + outward * (wide * 0.5f + 0.1f);
        (Vector2 At, Vector2 Across) On(float s)
        {
            if (turn < 0.01f) return (start + down * s, outward);
            float radius = length / turn, a = s / radius;
            var (sin, cos) = MathF.SinCos(a);
            return (start + down * (sin * radius) + outward * ((1f - cos) * radius), outward * cos - down * sin);
        }
        // Right and left are of someone who goes down.
        float right = p.ToLeft ? -1f : 1f;
        var treads = new (Vector2, Vector2, Vector2, Vector2)[count - 1];
        for (int i = 0; i < treads.Length; i++)
        {
            var (a, b) = (On(i * Tread), On((i + 1) * Tread));
            Vector2 ra = a.Across * (right * wide * 0.5f), rb = b.Across * (right * wide * 0.5f);
            treads[i] = (a.At + ra, a.At - ra, b.At + rb, b.At - rb);
        }
        return new(landing, treads, rise / count);
    }

    /// <summary>Whether steps or their landing stand in front of an opening of a lower floor.</summary>
    private static bool Behind(HouseDesign d, HousePart p, HouseOpening o)
    {
        if (o.Side != p.Side || o.Floor >= p.Floor) return false;
        var steps = StepsOf(d, p);
        Vector2 outward = Outward(p.Side), right = Rightward(p.Side);
        float near = Reach(d.Floors[p.Floor], p.Side) + (o.Kind == HouseOpeningKind.Window ? 0.5f : 1.3f), low = o.Along - o.Width * 0.5f - 0.1f, high = o.Along + o.Width * 0.5f + 0.1f;
        float y = Levels(d)[p.Floor].Floor, sill = Levels(d)[o.Floor].Floor + o.Sill;
        bool Crosses(Vector2 a, Vector2 b) => MathF.Min(Vector2.Dot(a, outward), Vector2.Dot(b, outward)) < near && MathF.Min(Vector2.Dot(a, right), Vector2.Dot(b, right)) < high && MathF.Max(Vector2.Dot(a, right), Vector2.Dot(b, right)) > low;
        if (Crosses(steps.Landing[0], steps.Landing[1])) return true;
        for (int i = 0; i < steps.Treads.Length; i++)
        {
            var t = steps.Treads[i];
            // The wall beside the steps is this much higher than they are.
            if (y - steps.Drop * (i + 1) + 0.9f < sill) break;
            if (Crosses(t.NearRight, t.FarRight) || Crosses(t.NearLeft, t.FarLeft)) return true;
        }
        return false;
    }

    private static bool InTheWay(HouseDesign d, HousePart p) => d.Openings.Any(o => o is { Floor: 0, Kind: not HouseOpeningKind.Window } && Behind(d, p, o));

    /// <summary>How much room a building takes around the middle of its main house, and its height to the highest ridge.</summary>
    public static Vector3 Size(HouseDesign design)
    {
        var d = Fitted(design);
        float high = 0f;
        var half = Vector2.Zero;
        foreach (var (h, at, _) in Volumes(d))
        {
            high = MathF.Max(high, Levels(h)[^1].Top - FloorY + h.Roof.Lift + h.Roof.Height);
            half = Vector2.Max(half, Vector2.Abs(at) + Half(h.Floors[0]));
            foreach (var p in h.Parts.Where(p => p.Kind == HousePartKind.Steps))
            {
                var s = StepsOf(h, p);
                foreach (var c in s.Treads.SelectMany(t => new[] { t.FarLeft, t.FarRight }).Concat(s.Landing)) half = Vector2.Max(half, Vector2.Abs(at + c) + new Vector2(0.3f));
            }
            foreach (var p in h.Parts.Where(p => p.Kind == HousePartKind.Buttress)) half = Vector2.Max(half, Vector2.Abs(at + OnWall(h.Floors[0], p.Side, p.Along, p.Out)));
            // Outside of the door of a wing there is a landing.
            if (at != Vector2.Zero)
                foreach (var o in h.Openings.Where(o => o.Floor == 0 && o.Kind != HouseOpeningKind.Window && o.Side != HouseSide.Front))
                    half = Vector2.Max(half, Vector2.Abs(at + OnWall(h.Floors[0], o.Side, o.Along, 1.8f)));
        }
        return new Vector3(half.X * 2f + d.Shape.Flare * 2f, high, half.Y * 2f + d.Shape.Flare * 2f);
    }

    public static HouseWing NewWing(HouseDesign d, HouseSide side)
    {
        bool across = side is HouseSide.Front or HouseSide.Back;
        var wing = new HouseWing { Side = side };
        wing.House = new HouseDesign
        {
            Floors = [new HouseFloor { Width = across ? 5f : 5.5f, Depth = 5f, Height = d.Floors[0].Height }],
            Roof = new HouseRoof { Height = 2.2f, Turned = across },
        };
        foreach (var at in Enum.GetValues<HouseSide>())
            if (at != Opposite(side)) wing.House.Openings.Add(new HouseOpening { Side = at, Sill = 0.85f, Top = HouseTop.Round });
        return wing;
    }

    /// <summary>A plain house to begin with.</summary>
    public static HouseDesign Blank() => new()
    {
        Floors = [new HouseFloor { Width = 7f, Depth = 7f, Height = 3f }],
        Openings = [NewOpening(HouseOpeningKind.Door)],
    };
}
