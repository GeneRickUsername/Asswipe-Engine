using System.Globalization;
using System.Numerics;
using Asswipe.Shared.Craft;

namespace Asswipe.Client.Systems.Editor;

/// <summary>A number of what is picked in the Hull Editor.</summary>
public sealed record HullSlider<T>(string Id, string Label, string Unit, float Min, float Max, float Step, Func<T, float> Get, Action<HullCage, T, float> Set, Func<T, bool>? When = null)
{
    public string Show(T of) => $"{Get(of).ToString("0.##", CultureInfo.InvariantCulture)} {Unit}".TrimEnd();
}

/// <summary>The sliders of the Hull Editor: for a stamp, for a plate of the hull, and for the whole hull.</summary>
public static class HullSliders
{
    private static bool House(HullStamp s) => s.IsHouse;
    private static bool Opening(HullStamp s) => !s.IsHouse;

    public static readonly HullSlider<HullStamp>[] OfStamp =
    [
        new("housewidth", "Width", "m", 0.4f, 12f, 0.1f, s => s.Width, (c, s, v) => HullStamping.Resize(c, s, v, s.Height, s.Rise), House),
        new("houselength", "Length", "m", 0.4f, 20f, 0.1f, s => s.Height, (c, s, v) => HullStamping.Resize(c, s, s.Width, v, s.Rise), House),
        new("rise", "Height", "m", 0.1f, 6f, 0.05f, s => s.Rise, (c, s, v) => HullStamping.Resize(c, s, s.Width, s.Height, v), House),
        new("width", "Width", "cm", 5f, 300f, 1f, s => s.Width * 100f, (c, s, v) => HullStamping.Resize(c, s, v / 100f, s.Height, s.Rise), Opening),
        new("height", "Height", "cm", 5f, 300f, 1f, s => s.Height * 100f, (c, s, v) => HullStamping.Resize(c, s, s.Width, v / 100f, s.Rise), Opening),
        new("turn", "Turn", "deg", -180f, 180f, 5f, s => s.Turn, (_, s, v) => s.Turn = v),
        new("corner", "Round corners", "cm", 0f, 100f, 1f, s => s.Corner * 100f, (_, s, v) => s.Corner = v / 100f, s => s.Shape == HullStampShape.Square),
        new("taper", "Narrower on top", "%", 0f, 60f, 1f, s => s.Taper * 100f, (_, s, v) => s.Taper = v / 100f, House),
        new("peak", "Roof peak", "m", 0f, 3f, 0.05f, s => s.RoofPeak, (_, s, v) => s.RoofPeak = v, s => s.IsHouse && s.Roof),
        new("rimwidth", "Frame width", "cm", 0f, 30f, 1f, s => s.RimWidth * 100f, (_, s, v) => s.RimWidth = v / 100f, Opening),
        new("rimheight", "Frame stands out", "cm", 0f, 60f, 1f, s => s.RimHeight * 100f, (_, s, v) => s.RimHeight = v / 100f, s => !s.IsHouse && s.RimWidth > 0f),
        new("thickness", "Thickness", "mm", 4f, 200f, 1f, s => s.ThicknessMm, (_, s, v) => s.ThicknessMm = v, s => s.IsHouse || s.Fill is HullStampFill.Glass or HullStampFill.Lid),
    ];

    public static readonly HullSlider<HullFace>[] OfPlate =
    [
        new("armor", "Armor", "mm", 2f, 300f, 1f, f => f.ThicknessMm, (_, f, v) => f.ThicknessMm = v),
    ];

    public static readonly HullSlider<HullCage>[] OfHull =
    [
        new("hullwidth", "Width", "m", 0.5f, 20f, 0.1f, c => Size(c).X, (c, _, v) => Stretch(c, 0, v)),
        new("hullheight", "Height", "m", 0.5f, 12f, 0.1f, c => Size(c).Y, (c, _, v) => Stretch(c, 1, v)),
        new("hulllength", "Length", "m", 0.5f, 80f, 0.5f, c => Size(c).Z, (c, _, v) => Stretch(c, 2, v), c => Size(c).Z > 0.01f),
        new("round", "Rounded", "", 0f, 2f, 1f, c => c.SubdivisionLevel, (c, _, v) => Round(c, (int)v)),
        new("allarmor", "All armor", "mm", 2f, 300f, 1f, c => c.Faces.Where(f => f.Sector == HullSectorKind.Solid).Select(f => f.ThicknessMm).DefaultIfEmpty(0f).Average(), (c, _, v) =>
        {
            foreach (var f in c.Faces) if (f.Sector == HullSectorKind.Solid) f.ThicknessMm = v;
        }),
    ];

    /// <summary>Of the corners of the hull, without what is stamped into it.</summary>
    public static Vector3 Size(HullCage cage)
    {
        if (cage.Vertices.Count == 0) return Vector3.Zero;
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        foreach (var v in cage.Vertices) (low, high) = (Vector3.Min(low, v.Position), Vector3.Max(high, v.Position));
        return high - low;
    }

    private static void Stretch(HullCage cage, int axis, float to)
    {
        float now = Size(cage)[axis];
        if (now < 0.01f) return;
        var by = Vector3.One;
        by[axis] = to / now;
        HullStamping.Stretch(cage, by);
    }

    /// <summary>The same steps of softness as the Factory Floor has. How each edge was before is lost when it changes.</summary>
    private static void Round(HullCage cage, int level)
    {
        level = Math.Clamp(level, 0, 2);
        if (level == cage.SubdivisionLevel) return;
        cage.SubdivisionLevel = level;
        cage.SetAllEdgeCreases(level == 0 ? 1f : level == 1 ? 0.35f : 0.08f);
    }
}
