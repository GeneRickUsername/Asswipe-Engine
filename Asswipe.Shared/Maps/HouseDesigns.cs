using System.Numerics;
using Asswipe.Shared.Editor;
using Asswipe.Shared.Prototypes.Maps;

namespace Asswipe.Shared.Maps;

/// <summary>What can be built of a <see cref="HouseDesign"/>, and the changes to one that touch many of its values at once.</summary>
public static class HouseDesigns
{
    public const int MostFloors = 4, MostVersions = 4;
    public const float WallThick = 0.28f;
    /// <summary>Highest step of a staircase (m). Well under the step height of a character, so walking up never turns into climbing.</summary>
    public const float HighestStep = 0.20f;
    /// <summary>Free width on each side of a flight of stairs (m), for the shoulders.</summary>
    public const float StairMargin = 0.30f;

    private const float ShortestStep = 0.24f;
    private const float BesideOpening = 0.14f;

    private static float Within(float v, float low, float high) => float.IsFinite(v) ? Math.Clamp(v, low, MathF.Max(low, high)) : low;

    /// <summary>Length of the wall that openings of <paramref name="side"/> are in.</summary>
    public static float WallLength(HouseFloor floor, HouseSide side) => side is HouseSide.Front or HouseSide.Back ? floor.Width : floor.Depth - WallThick * 2f;

    /// <summary>
    /// A copy that can be built and walked into, whatever <paramref name="design"/> says: with a front door, stairs to every floor and
    /// nothing outside of the wall it is in. Openings without room are left out.
    /// </summary>
    public static HouseDesign Fitted(HouseDesign design)
    {
        var d = StateCopy.Of(design);
        d.Plinth = Within(d.Plinth, 0.02f, 1f);
        if (d.Floors.Count == 0) d.Floors.Add(new HouseFloor());
        if (d.Floors.Count > MostFloors) d.Floors.RemoveRange(MostFloors, d.Floors.Count - MostFloors);
        FitFloors(d.Floors);
        FitOpenings(d);
        FitRoof(d);
        d.Parts.RemoveAll(p => !FitPart(d, p));
        FitShape(d.Shape);
        return d;
    }

    private static void FitFloors(List<HouseFloor> floors)
    {
        for (int i = 0; i < floors.Count; i++)
        {
            var f = floors[i];
            // A floor never is smaller than the one it stands on, which has no roof of its own.
            float leastWidth = i == 0 ? (floors.Count > 1 ? 5f : 4f) : floors[i - 1].Width, leastDepth = i == 0 ? (floors.Count > 1 ? 6.4f : 4f) : floors[i - 1].Depth;
            f.Width = Within(f.Width, leastWidth, i == 0 ? 18f : leastWidth + 2.4f);
            f.Depth = Within(f.Depth, leastDepth, i == 0 ? 16f : leastDepth + 2.4f);
            f.Height = Within(f.Height, 2.6f, 5.5f);
            f.Lift = Within(f.Lift, 0.02f, 0.3f);
            f.Brackets = Math.Clamp(f.Brackets, 0, 12);
            f.SideBrackets = Math.Clamp(f.SideBrackets, 0, 12);
        }
        for (int i = 0; i < floors.Count; i++)
        {
            var f = floors[i];
            if (i == floors.Count - 1) { f.Stairs = null; continue; }
            var s = f.Stairs ??= NewStairs(f, i);
            float rise = f.Height + floors[i + 1].Lift, inside = f.Depth * 0.5f - WallThick;
            s.Width = Within(s.Width, 1f, 1.8f);
            float side = f.Width * 0.5f - WallThick - s.Width * 0.5f - 0.02f;
            s.X = Within(s.X, -side, side);
            s.Run = Within(s.Run, MathF.Ceiling(rise / HighestStep) * ShortestStep, inside * 2f - 1.2f);
            s.Z = Within(s.Z, -inside + 0.35f, inside - 0.85f - s.Run);
        }
    }

    /// <summary>Stairs in the back left corner, or the back right one on every other floor.</summary>
    public static HouseStairs NewStairs(HouseFloor floor, int index)
    {
        float x = floor.Width * 0.5f - 0.95f;
        return new HouseStairs { X = index % 2 == 0 ? -x : x, Z = -floor.Depth * 0.5f + 0.8f };
    }

    private static void FitOpenings(HouseDesign d)
    {
        d.Openings.RemoveAll(o => o.Floor < 0 || o.Floor >= d.Floors.Count);
        foreach (var o in d.Openings)
        {
            var f = d.Floors[o.Floor];
            // Upstairs a door would lead into the air.
            if (o.Kind == HouseOpeningKind.Door && o.Floor > 0) { o.Kind = HouseOpeningKind.Window; o.Sill = MathF.Max(o.Sill, 0.6f); }
            FitOpening(f, o);
        }
        if (!d.Openings.Any(o => o is { Kind: HouseOpeningKind.Door, Side: HouseSide.Front }))
        {
            var door = NewOpening(HouseOpeningKind.Door);
            FitOpening(d.Floors[0], door);
            d.Openings.Insert(0, door);
        }

        // Doors take their place first.
        var placed = new List<HouseOpening>();
        foreach (var o in d.Openings.OrderByDescending(o => o.Kind))
            if (!placed.Any(p => p.Floor == o.Floor && p.Side == o.Side && MathF.Abs(p.Along - o.Along) < (p.Width + o.Width) * 0.5f + BesideOpening))
                placed.Add(o);
        d.Openings.RemoveAll(o => !placed.Contains(o));
    }

    private static void FitOpening(HouseFloor f, HouseOpening o)
    {
        bool door = o.Kind == HouseOpeningKind.Door;
        float wall = WallLength(f, o.Side);
        o.Width = Within(o.Width, door ? 1f : 0.45f, wall - 0.6f);
        o.Along = Within(o.Along, -(wall - o.Width) * 0.5f + 0.15f, (wall - o.Width) * 0.5f - 0.15f);
        o.Sill = door ? 0f : Within(o.Sill, 0.3f, f.Height - 0.8f);
        o.Height = Within(o.Height, door ? 2.1f : 0.45f, f.Height - o.Sill - 0.16f);
    }

    public static HouseOpening NewOpening(HouseOpeningKind kind) => kind == HouseOpeningKind.Door
        ? new HouseOpening { Kind = kind, Width = 1.28f, Height = 2.34f, Top = HouseTop.Round }
        : new HouseOpening { Kind = kind, Sill = 0.85f, Top = HouseTop.Round };

    private static void FitRoof(HouseDesign d)
    {
        var (r, top) = (d.Roof, d.Floors[^1]);
        r.Height = Within(r.Height, 0.9f, 9f);
        r.Overhang = Within(r.Overhang, 0.1f, 1.2f);
        r.Lift = Within(r.Lift, 0.05f, 0.5f);
        r.MouldingLift = Within(r.MouldingLift, -0.1f, 0.1f);
        r.MouldingHeight = Within(r.MouldingHeight, 0.08f, 0.5f);
        r.MouldingOver = Within(r.MouldingOver, 0.1f, 1f);
        // Where a dormer may end: inside the slanted edge of a hip roof.
        float halfWidth = top.Width * 0.5f + r.Overhang, halfDepth = top.Depth * 0.5f + r.Overhang;
        float end = r.Kind == HouseRoofKind.Gable ? halfWidth - 0.6f
            : halfWidth - (halfWidth - MathF.Max(0.5f, halfWidth - halfDepth * 0.55f)) * 0.76f - 0.2f;
        var placed = new List<HouseDormer>();
        foreach (var w in r.Dormers.OrderBy(w => w.Along))
        {
            w.Width = Within(w.Width, 0.9f, 2.6f);
            if (r.Height < 1.8f || end * 2f < w.Width) continue;
            w.Along = Within(w.Along, -end + w.Width * 0.5f, end - w.Width * 0.5f);
            if (placed.Count == 0 || w.Along - placed[^1].Along >= (w.Width + placed[^1].Width) * 0.5f + 0.25f) placed.Add(w);
        }
        r.Dormers = placed;
    }

    private static bool FitPart(HouseDesign d, HousePart p)
    {
        p.Floor = Math.Clamp(p.Floor, 0, d.Floors.Count - 1);
        var (f, top) = (d.Floors[p.Floor], d.Floors[^1]);
        switch (p.Kind)
        {
            case HousePartKind.Porch:
                p.Width = Within(p.Width, 1f, f.Width);
                p.Out = Within(p.Out, 0.3f, 1.6f);
                p.Up = Within(p.Up, 2.2f, f.Height);
                break;
            case HousePartKind.Bay:
                p.Width = Within(p.Width, 1f, f.Width - 0.3f);
                p.Height = Within(p.Height, 1.5f, f.Height);
                p.Out = Within(p.Out, 0.3f, 1.2f);
                p.Up = Within(p.Up, 0f, f.Height - 1.5f);
                break;
            case HousePartKind.Sign:
                p.Up = Within(p.Up, 2.5f, f.Height);
                break;
            case HousePartKind.Turret:
                if (p.Floor == 0) return false;
                p.Width = Within(p.Width, 1.7f, MathF.Min(3.4f, MathF.Min(f.Width, f.Depth) * 0.45f));
                p.Height = Within(p.Height, 3f, 8f);
                p.Up = Within(p.Up, -0.6f, 0f);
                p.Out = Within(p.Out, p.Width * 0.72f, p.Width * 1.1f);
                p.Peak = Within(p.Peak, 1f, 8f);
                return true;
            case HousePartKind.Chimney:
                p.Along = Within(p.Along, -top.Width * 0.5f + 0.5f, top.Width * 0.5f - 0.5f);
                p.Forward = Within(p.Forward, -top.Depth * 0.5f + 0.5f, top.Depth * 0.5f - 0.5f);
                p.Height = Within(p.Height, 1f, 8f);
                // It begins inside the roof.
                p.Up = Within(p.Up, 0.3f, MathF.Max(0.3f, d.Roof.Height * (1f - MathF.Abs(p.Forward) / (top.Depth * 0.5f + d.Roof.Overhang)) - 0.3f));
                return true;
        }
        float wall = WallLength(f, p.Kind == HousePartKind.Sign ? p.Side : HouseSide.Front), wide = p.Kind == HousePartKind.Sign ? 0.2f : p.Width;
        p.Along = Within(p.Along, -(wall - wide) * 0.5f, (wall - wide) * 0.5f);
        return true;
    }

    public static HousePart NewPart(HousePartKind kind, HouseDesign d) => kind switch
    {
        HousePartKind.Porch => new HousePart { Kind = kind, Up = 2.75f, Width = 2.1f, Out = 0.8f },
        HousePartKind.Bay => new HousePart { Kind = kind, Floor = d.Floors.Count - 1, Up = 0.05f, Width = 2.1f, Height = 2.15f, Out = 0.75f },
        HousePartKind.Sign => new HousePart { Kind = kind, Up = 2.72f },
        HousePartKind.Turret => new HousePart { Kind = kind, Floor = d.Floors.Count - 1, Up = -0.33f, Width = 2.2f, Height = d.Floors[^1].Height + 0.75f, Out = 1.78f, Peak = 3.55f, Top = HouseTop.Round },
        _ => new HousePart { Kind = HousePartKind.Chimney, Along = d.Floors[^1].Width * 0.28f, Forward = -1f, Up = 0.9f, Height = 2.7f },
    };

    private static void FitShape(HouseShape s)
    {
        s.Flare = Within(s.Flare, 0f, 0.9f);
        s.LeanRight = Within(s.LeanRight, -8f, 8f);
        s.LeanForward = Within(s.LeanForward, -8f, 8f);
        s.Bulge = Within(s.Bulge, 0f, 0.5f);
        s.Twist = Within(s.Twist, -10f, 10f);
        s.Wobble = Within(s.Wobble, 0f, 0.35f);
        s.Sag = Within(s.Sag, 0f, 1.2f);
        s.Curl = Within(s.Curl, 0f, 0.8f);
        s.Versions = Math.Clamp(s.Versions, 1, MostVersions);
    }

    /// <summary>How crooked a house can be made in one go.</summary>
    public static readonly (string Name, HouseShape Shape)[] Presets =
    [
        ("Straight", new HouseShape()),
        ("Slightly crooked", new HouseShape { Flare = 0.15f, LeanRight = 1.2f, Bulge = 0.05f, Twist = 1f, Wobble = 0.06f, Sag = 0.2f, Curl = 0.1f, Versions = 3 }),
        ("Storybook", new HouseShape { Flare = 0.45f, LeanRight = 3f, LeanForward = -1f, Bulge = 0.12f, Twist = 2.5f, Wobble = 0.14f, Sag = 0.5f, Curl = 0.3f, Versions = 4 }),
    ];

    public static string PresetOf(HouseShape shape)
    {
        foreach (var (name, preset) in Presets)
            if (StateCopy.Same(WithSeed(preset, shape.Seed), shape)) return name;
        return "Custom";
    }

    public static HouseShape WithSeed(HouseShape preset, int seed)
    {
        var made = StateCopy.Of(preset);
        made.Seed = seed;
        return made;
    }

    /// <summary>Makes the whole house wider and deeper. Everything keeps its place on its wall.</summary>
    public static void Resize(HouseDesign d, float width, float depth)
    {
        if (d.Floors.Count == 0) return;
        float wider = width - d.Floors[0].Width, deeper = depth - d.Floors[0].Depth;
        var was = d.Floors.Select(f => new HouseFloor { Width = f.Width, Depth = f.Depth }).ToList();
        foreach (var f in d.Floors) { f.Width += wider; f.Depth += deeper; }
        float Wide(int floor) => d.Floors[floor].Width / was[floor].Width;
        float Deep(int floor) => d.Floors[floor].Depth / was[floor].Depth;
        foreach (var o in d.Openings)
            if (o.Floor >= 0 && o.Floor < d.Floors.Count) o.Along *= o.Side is HouseSide.Front or HouseSide.Back ? Wide(o.Floor) : Deep(o.Floor);
        foreach (var w in d.Roof.Dormers) w.Along *= Wide(d.Floors.Count - 1);
        foreach (var p in d.Parts)
        {
            int floor = p.Kind == HousePartKind.Chimney ? d.Floors.Count - 1 : Math.Clamp(p.Floor, 0, d.Floors.Count - 1);
            p.Along *= p.Kind == HousePartKind.Sign && p.Side is HouseSide.Right or HouseSide.Left ? Deep(floor) : Wide(floor);
            p.Forward *= Deep(floor);
        }
        // Stairs stay as far from the walls next to them as they were.
        foreach (var s in d.Floors.Select(f => f.Stairs).OfType<HouseStairs>())
        {
            s.X += s.X < 0f ? -wider * 0.5f : wider * 0.5f;
            s.Z -= deeper * 0.5f;
        }
    }

    /// <summary>Puts a floor like the highest one on top of it.</summary>
    public static bool AddFloor(HouseDesign d)
    {
        if (d.Floors.Count is 0 or >= MostFloors) return false;
        int from = d.Floors.Count - 1;
        var below = d.Floors[from];
        var added = StateCopy.Of(below);
        added.Stairs = null;
        added.Lift = 0.08f;
        below.Stairs = NewStairs(below, from);
        d.Floors.Add(added);
        foreach (var o in d.Openings.Where(o => o.Floor == from).ToList())
        {
            var copy = StateCopy.Of(o);
            copy.Floor++;
            if (copy.Kind == HouseOpeningKind.Door) (copy.Kind, copy.Sill, copy.Height) = (HouseOpeningKind.Window, 0.8f, 1.5f);
            d.Openings.Add(copy);
        }
        foreach (var p in d.Parts.Where(p => p.Kind == HousePartKind.Turret)) p.Floor++;
        return true;
    }

    public static bool RemoveFloor(HouseDesign d, int floor)
    {
        if (d.Floors.Count <= 1 || floor < 0 || floor >= d.Floors.Count) return false;
        d.Floors.RemoveAt(floor);
        d.Openings.RemoveAll(o => o.Floor == floor);
        d.Parts.RemoveAll(p => p.Floor == floor && p.Kind is not (HousePartKind.Turret or HousePartKind.Chimney));
        foreach (var o in d.Openings) if (o.Floor > floor) o.Floor--;
        foreach (var p in d.Parts) if (p.Floor > floor || p.Kind == HousePartKind.Turret && p.Floor == d.Floors.Count) p.Floor--;
        d.Floors[^1].Stairs = null;
        return true;
    }

    /// <summary>How far toward the street from the middle of the house a door in the right wall of its ground floor is (m), or none.</summary>
    public static float? SideDoor(HouseDesign design) =>
        Fitted(design).Openings.Find(o => o is { Floor: 0, Kind: HouseOpeningKind.Door, Side: HouseSide.Right }) is { } door ? -door.Along : null;

    /// <summary>Width and depth on the ground, and height to the ridge.</summary>
    public static Vector3 Size(HouseDesign design)
    {
        var d = Fitted(design);
        float high = d.Roof.Lift + d.Roof.Height;
        for (int i = 0; i < d.Floors.Count; i++) high += d.Floors[i].Height + (i > 0 ? d.Floors[i].Lift : 0f);
        float around = d.Shape.Flare * 2f;
        return new Vector3(d.Floors[0].Width + around, high, d.Floors[0].Depth + around);
    }
}
