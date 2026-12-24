using System.Numerics;

namespace Asswipe.Shared.Combat;

/// <summary>The maths of two surfaces held against each other. A fraction runs from 0 at the grip to 1 at the tip.</summary>
public static class BindMath
{
    /// <summary>Where along each segment the two are closest.</summary>
    public static (float A, float B) Closest(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1)
    {
        BlockMath.ClosestPoints(a0, a1, b0, b1, out var onA, out var onB);
        return (Fraction(a0, a1, onA), Fraction(b0, b1, onB));
    }

    private static float Fraction(Vector3 from, Vector3 to, Vector3 at)
    {
        Vector3 d = to - from;
        float l = d.LengthSquared();
        return l > 1e-9f ? Math.Clamp(Vector3.Dot(at - from, d) / l, 0f, 1f) : 0f;
    }

    /// <summary>Moves a contact along its surface toward <paramref name="want"/>, at most <paramref name="metres"/> of a surface
    /// <paramref name="length"/> long. Nearly parallel blades have a closest point that jumps from end to end: this slides there.</summary>
    public static float Slide(float at, float want, float metres, float length)
    {
        float most = metres / MathF.Max(1e-3f, length);
        return at + Math.Clamp(want - at, -most, most);
    }

    /// <summary>The direction square to both surfaces, on the side <paramref name="last"/> points to, so the blades never swap
    /// sides. Nearly parallel surfaces keep the last one.</summary>
    public static Vector3 Normal(Vector3 alongA, Vector3 alongB, Vector3 last)
    {
        Vector3 n = Vector3.Cross(alongA, alongB);
        float sine = n.Length() / MathF.Max(1e-6f, alongA.Length() * alongB.Length());
        if (sine < 0.1f) return last;
        n = Vector3.Normalize(n);
        return Vector3.Dot(n, last) < 0f ? -n : n;
    }

    /// <summary>
    /// How far each surface moves to bring the two back into touch: apart when they overlap, together when there is a gap.
    /// A sits on the <paramref name="normal"/>'s side. Whoever has <paramref name="control"/> (-1..1, A's) gives way less.
    /// <paramref name="caught"/>: the contact has run down to a grip, which stops it from sliding off that end.
    /// </summary>
    public static (Vector3 A, Vector3 B) Correct(Vector3 onA, Vector3 onB, Vector3 normal, float radii, float control, bool caught = false)
    {
        Vector3 apart = onA - onB;
        float off = Vector3.Dot(apart, normal);
        Vector3 close = normal * (off - radii);
        if (caught) close += apart - normal * off;
        float share = (1f - Math.Clamp(control, -1f, 1f)) * 0.5f;
        return (-close * share, close * (1f - share));
    }

    /// <summary>Contact near the grip is strong and near the tip is weak: half of <paramref name="range"/> either way.</summary>
    public static float Leverage(float fraction, float range) => (0.5f - Math.Clamp(fraction, 0f, 1f)) * range;

    /// <summary>What the heavier surface is worth: so much per doubling, up to a limit.</summary>
    public static float Weight(float mine, float theirs, float perDoubling, float most) =>
        Math.Clamp(MathF.Log2(MathF.Max(0.05f, mine) / MathF.Max(0.05f, theirs)) * perDoubling, -most, most);
}
