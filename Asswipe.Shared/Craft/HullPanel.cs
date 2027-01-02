using System.Numerics;

namespace Asswipe.Shared.Craft;

/// <summary>A corner of a <see cref="HullPanel"/>: where it is on the outside and on the inside of the plating.</summary>
public struct HullCorner
{
    public Vector3 Outer, Inner, Normal;
    public Vector4 Color;
    /// <summary>What is at the edge from this corner to the next.</summary>
    public HullEdgeKind Edge;
    /// <summary>In the plane of the stamp that is being cut.</summary>
    internal Vector2 Flat;

    internal static HullCorner Between(in HullCorner a, in HullCorner b, float t) => new()
    {
        Outer = Vector3.Lerp(a.Outer, b.Outer, t),
        Inner = Vector3.Lerp(a.Inner, b.Inner, t),
        Normal = Vector3.Lerp(a.Normal, b.Normal, t),
        Color = Vector4.Lerp(a.Color, b.Color, t),
        Flat = Vector2.Lerp(a.Flat, b.Flat, t)
    };
}

public enum HullEdgeKind : byte
{
    /// <summary>More plating.</summary>
    Joined,
    /// <summary>Nothing: the thickness of the plating shows.</summary>
    Bare,
    /// <summary>It was just cut.</summary>
    Cut
}

/// <summary>A flat, convex piece of plating with a thickness, or of a hole in it.</summary>
public sealed class HullPanel
{
    public List<HullCorner> Corners = [];
    public Vector3 Normal;
    /// <summary>The stamp that made it (<see cref="PlacedStamp.Key"/>). 0: the hull.</summary>
    public int Owner;
    /// <summary>The stamp whose surface it is part of: for a hole or a pane that of the wall around it. 0: the hull.</summary>
    public int On;
    /// <summary>The face of the cage that it is part of, or -1.</summary>
    public int Face = -1;
    /// <summary>The evaluated face that it still is as a whole, or -1 once it has been cut.</summary>
    internal int Whole = -1;
    public HullSectorKind Sector;
    public HullMaterialKind Material;
    public int Paint;
    public float ThicknessMm, Tile = 1f;
    public bool Smooth;
    /// <summary>Along the last cut, so that boxes line up with the hole.</summary>
    internal Vector3 Along;

    public bool IsPlating => Sector is HullSectorKind.Solid or HullSectorKind.Glass;

    public Vector3 Middle
    {
        get
        {
            var sum = Vector3.Zero;
            foreach (var c in Corners) sum += c.Outer;
            return sum / Math.Max(1, Corners.Count);
        }
    }

    public float Area
    {
        get
        {
            var sum = Vector3.Zero;
            for (int i = 1; i < Corners.Count - 1; i++) sum += Vector3.Cross(Corners[i].Outer - Corners[0].Outer, Corners[i + 1].Outer - Corners[0].Outer);
            return sum.Length() * 0.5f;
        }
    }

    internal HullPanel With(List<HullCorner> corners)
    {
        var made = (HullPanel)MemberwiseClone();
        (made.Corners, made.Whole) = (corners, -1);
        return made;
    }
}

/// <summary>A side of a frame, a bar, or of the plating around a hole.</summary>
/// <param name="Owner">The stamp it is from (<see cref="PlacedStamp.Key"/>).</param>
public readonly record struct HullTrim(Vector3 A, Vector3 B, Vector3 C, Vector3 D, int Owner, int Paint, float Tile);

/// <summary>A stamp where it ended up. A mirrored one is there twice.</summary>
public sealed class PlacedStamp
{
    public required HullStamp Stamp;
    /// <summary>The stamp's id, with a bit for every mirror it was seen in.</summary>
    public int Key;
    public PlacedStamp? Host;
    public int HostKey => Host?.Key ?? 0;
    /// <summary>The other one of a mirrored stamp, or on it.</summary>
    public bool Flipped;
    /// <summary>It faces <see cref="Out"/>, with <see cref="Right"/> and <see cref="Up"/> as its picture has them.</summary>
    public Vector3 Center, Right, Up, Out;
    /// <summary>There is no plating under it, so nothing was made.</summary>
    public bool Loose;
    /// <summary>It opens into the hull, and not only into a house with a floor.</summary>
    public bool IntoHull;
    public List<Vector2> Outline = [];

    public Vector3 At(Vector2 flat, float high = 0f) => Center + Right * flat.X + Up * flat.Y + Out * high;
    public Vector2 Flat(Vector3 point) => new(Vector3.Dot(point - Center, Right), Vector3.Dot(point - Center, Up));
    public float High(Vector3 point) => Vector3.Dot(point - Center, Out);
    public Vector3 ToLocal(Vector3 point) => new(Flat(point), High(point));
    public Vector3 FromLocal(Vector3 local) => At(new Vector2(local.X, local.Y), local.Z);
    public Vector3 TurnToLocal(Vector3 way) => new(Vector3.Dot(way, Right), Vector3.Dot(way, Up), Vector3.Dot(way, Out));
    public Vector3 TurnFromLocal(Vector3 way) => Right * way.X + Up * way.Y + Out * way.Z;

    /// <summary>A lid that is tall enough to walk through and stands in a wall.</summary>
    public bool IsDoor => Stamp.Fill == HullStampFill.Lid && !Stamp.IsHouse && MathF.Abs(Out.Y) < 0.5f && Stamp.Height >= 1.2f;
    public bool LetsThrough => Stamp.Fill is HullStampFill.Hole or HullStampFill.Lid;
}

/// <summary>What is under the mouse.</summary>
/// <param name="Key">The stamp, or 0 for the hull.</param>
/// <param name="Face">The face of the cage, or -1.</param>
public readonly record struct HullPick(float Distance, Vector3 Point, Vector3 Normal, int Key, int Face, HullSectorKind Sector);
