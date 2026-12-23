using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Space;

/// <summary>Space cut into cubes, each with its own middle to count from.</summary>
public static class SpacePatch
{
    /// <summary>The middle to count from: the one so far, until <paramref name="at"/> is far enough out of its patch.</summary>
    /// <param name="leave">How many widths from the middle that is.</param>
    public static Vector3D<double> Middle(in Vector3D<double> now, in Vector3D<double> at, double width, double leave)
    {
        if (!(width > 0) || !double.IsFinite(at.X + at.Y + at.Z)) return now;
        var off = at - now;
        if (Math.Max(Math.Abs(off.X), Math.Max(Math.Abs(off.Y), Math.Abs(off.Z))) <= width * Math.Max(0.5, leave)) return now;
        return new Vector3D<double>(Math.Round(at.X / width), Math.Round(at.Y / width), Math.Round(at.Z / width)) * width;
    }
}
