using System.Numerics;
using Asswipe.Shared.Prototypes.Craft;

namespace Asswipe.Shared.Craft;

/// <summary>Puts stamps into a hull, moves them, and takes them out. This is what the Hull Editor does.</summary>
public static class HullStamping
{
    /// <summary>What lies flatter than this (the height of its normal) is a deck, so a house on it stands upright.</summary>
    private const float DeckSlope = 0.5f;

    /// <summary>
    /// Stamps a design with all its parts into the hull at a picked place. On a house it becomes part of the house.
    /// </summary>
    /// <param name="find">Finds the designs of the parts.</param>
    /// <returns>The new stamp, or null if the place has no plating.</returns>
    public static HullStamp? Put(HullCage cage, HullStampPrototype design, in HullPick pick, Func<string, HullStampPrototype?> find, float turn = 0f, bool mirror = false)
    {
        var made = design.Stamp.Copy();
        (made.Id, made.Name, made.Turn, made.Mirror) = (NextId(cage), design.Name, turn, mirror);
        if (!Move(cage, made, pick)) return null;
        cage.Stamps.Add(made);
        foreach (var part in design.Parts)
        {
            if (find(part.Use) is not { } use) continue;
            var on = use.Stamp.Copy();
            (on.Id, on.Parent, on.Name, on.Position, on.Out, on.Mirror) = (NextId(cage), made.Id, use.Name, part.At, part.Out, part.Mirror);
            if (part.Width > 0f) on.Width = part.Width;
            if (part.Height > 0f) on.Height = part.Height;
            cage.Stamps.Add(on);
        }
        cage.MarkDirty();
        return made;
    }

    private static int NextId(HullCage cage) => cage.Stamps.Count == 0 ? 1 : cage.Stamps.Max(s => s.Id) + 1;

    /// <summary>Puts a stamp at a picked place, also if it is not in the hull yet. What is on it comes along. False if it can't be there.</summary>
    public static bool Move(HullCage cage, HullStamp stamp, in HullPick pick)
    {
        var shell = HullCageMesher.SharedShell(cage);
        // A hatch or a window is no place for something else: it goes beside it, on what that is in.
        var host = shell.Find(pick.Key);
        while (host is { Stamp.IsHouse: false }) host = host.Host;
        // On itself or on something that is on it there is nothing to hold it.
        for (var at = host; at != null; at = at.Host)
            if (at.Stamp == stamp) return false;
        var (position, way) = (pick.Point, pick.Normal);
        if (host != null) (position, way) = (host.ToLocal(position), host.TurnToLocal(way));
        if (stamp.IsHouse)
        {
            var up = host == null ? Vector3.UnitY : Vector3.UnitZ;
            stamp.Upright = Vector3.Dot(way, up) > DeckSlope;
            if (stamp.Upright) way = up;
        }
        if (host is { Flipped: true }) (position.X, way.X) = (-position.X, -way.X);
        (stamp.Parent, stamp.Position, stamp.Out) = (host?.Stamp.Id ?? 0, position, way);
        cage.MarkDirty();
        return true;
    }

    /// <summary>Another one of a stamp, with all that is on it, in the same place.</summary>
    public static HullStamp Copy(HullCage cage, HullStamp stamp)
    {
        var made = stamp.Copy();
        made.Id = NextId(cage);
        var on = cage.Stamps.Where(s => s.Parent == stamp.Id).ToList();
        cage.Stamps.Add(made);
        foreach (var child in on) Copy(cage, child).Parent = made.Id;
        cage.MarkDirty();
        return made;
    }

    /// <summary>Takes out a stamp and all that is on it.</summary>
    public static void Remove(HullCage cage, int id)
    {
        if (cage.Stamps.RemoveAll(s => s.Id == id) > 0)
            foreach (var on in cage.Stamps.Where(s => s.Parent == id).ToList()) Remove(cage, on.Id);
        cage.MarkDirty();
    }

    /// <summary>Gives a stamp another size. What is on a house stays where it was along its walls, by share.</summary>
    public static void Resize(HullCage cage, HullStamp stamp, float width, float height, float rise)
    {
        var by = new Vector3(width / stamp.Width, height / stamp.Height, stamp.Rise > 0f ? rise / stamp.Rise : 1f);
        (stamp.Width, stamp.Height, stamp.Rise) = (width, height, rise);
        foreach (var on in cage.Stamps)
            if (on.Parent == stamp.Id) on.Position *= by;
        cage.MarkDirty();
    }

    /// <summary>Makes the whole hull longer, wider or higher. Stamps keep their size and move along.</summary>
    public static void Stretch(HullCage cage, Vector3 by)
    {
        for (int i = 0; i < cage.Vertices.Count; i++)
        {
            var v = cage.Vertices[i];
            v.Position *= by;
            cage.Vertices[i] = v;
        }
        foreach (var stamp in cage.Stamps)
            if (stamp.Parent == 0) stamp.Position *= by;
        cage.MarkDirty();
    }

    /// <summary>The faces on top of a hull that people could stand on. Where a turret goes is none.</summary>
    private static List<HullFace> Deck(HullCage cage)
    {
        float middle = cage.Vertices.Count > 0 ? (cage.Vertices.Min(v => v.Position.Y) + cage.Vertices.Max(v => v.Position.Y)) * 0.5f : 0f;
        return [.. HullCageMesher.SharedShell(cage).Panels.Where(p => p.Face >= 0 && p.On == 0 && p.Normal.Y > 0.7f && p.Middle.Y > middle).Select(p => cage.Faces[p.Face]).Distinct()
            .Where(f => f.Sector is HullSectorKind.Solid or HullSectorKind.Open)];
    }

    public static bool HasOpenDeck(HullCage cage) => Deck(cage).Any(f => f.Sector == HullSectorKind.Open);

    /// <summary>Puts plating over an open deck, or takes the plating off.</summary>
    public static void SetDeck(HullCage cage, bool open)
    {
        foreach (var face in Deck(cage)) face.Sector = open ? HullSectorKind.Open : HullSectorKind.Solid;
        cage.MarkDirty();
    }

    /// <summary>The stamps that don't touch the hull, and so are not there.</summary>
    public static IEnumerable<HullStamp> Loose(HullCage cage) => HullCageMesher.SharedShell(cage).Placed.Where(p => p.Loose).Select(p => p.Stamp).Distinct();
}
