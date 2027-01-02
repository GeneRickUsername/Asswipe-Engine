using System.Numerics;

namespace Asswipe.Shared.Craft;

/// <summary>The outline of a <see cref="HullStamp"/>.</summary>
public enum HullStampShape : byte { Square, Round, Arch }

/// <summary>What a <see cref="HullStamp"/> does to the plating inside its outline.</summary>
public enum HullStampFill : byte
{
    /// <summary>The plating stays. A house keeps the deck as its floor.</summary>
    Closed,
    /// <summary>A hole that goes through.</summary>
    Hole,
    /// <summary>A hole with a pane of armored glass in it.</summary>
    Glass,
    /// <summary>A hole with a lid on a hinge: a hatch, or a door if it stands in a wall.</summary>
    Lid,
    /// <summary>A hole with bars across it.</summary>
    Bars
}

/// <summary>
/// Something stamped into a <see cref="HullCage"/>: a hatch, a viewing port, a door or a whole deckhouse. It is kept as numbers and cut
/// into the plating anew by <see cref="HullShell"/> whenever the hull changes, so it can be moved, resized or taken out at any time and
/// follows the hull when that is reshaped. Lengths are in metres and angles in degrees.
/// </summary>
public sealed class HullStamp
{
    /// <summary>From 1 up. No two stamps of a hull have the same.</summary>
    public int Id { get; set; }
    /// <summary>The stamp that this one is on, such as the house of a window. 0: the hull itself.</summary>
    public int Parent { get; set; }
    /// <summary>What it was made from, to show to people.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Where it is, from the hull or from the foot of <see cref="Parent"/>. It slides along <see cref="Out"/> onto the plating.</summary>
    public Vector3 Position { get; set; }
    /// <summary>Which way it faces, in the same space as <see cref="Position"/>.</summary>
    public Vector3 Out { get; set; } = Vector3.UnitY;
    /// <summary>Turned around <see cref="Out"/>.</summary>
    public float Turn { get; set; }
    /// <summary>It faces <see cref="Out"/> exactly, instead of lying flat on the plating.</summary>
    public bool Upright { get; set; }
    /// <summary>There is another one on the other side.</summary>
    public bool Mirror { get; set; }

    public HullStampShape Shape { get; set; }
    public HullStampFill Fill { get; set; }
    public float Width { get; set; } = 0.6f;
    public float Height { get; set; } = 0.6f;
    /// <summary>How far the corners of a square are rounded.</summary>
    public float Corner { get; set; }
    /// <summary>The frame around it: how wide it is and how far it stands out. No width, no frame.</summary>
    public float RimWidth { get; set; }
    public float RimHeight { get; set; }

    /// <summary>How high its walls go up. 0: it has none and is only an opening.</summary>
    public float Rise { get; set; }
    /// <summary>How much smaller it is at the top, as a share.</summary>
    public float Taper { get; set; }
    public bool Roof { get; set; } = true;
    /// <summary>How much higher the middle of the roof is than its edge.</summary>
    public float RoofPeak { get; set; }

    /// <summary>Of its walls, its lid or its pane.</summary>
    public float ThicknessMm { get; set; } = 20f;
    public HullMaterialKind Material { get; set; } = HullMaterialKind.StructuralSteel;
    /// <summary>The material slot of its walls and frame (see <see cref="HullMaterials.Paints"/>).</summary>
    public int Paint { get; set; }

    /// <summary>It stands on the hull and has walls.</summary>
    public bool IsHouse => Rise > 0f;

    public HullStamp Copy() => (HullStamp)MemberwiseClone();

    /// <summary>Its corners seen from outside, counter-clockwise, around the middle.</summary>
    public List<Vector2> Outline()
    {
        const int RoundSides = 16, CornerSides = 4;
        float w = MathF.Max(0.02f, Width) * 0.5f, h = MathF.Max(0.02f, Height) * 0.5f;
        var points = new List<Vector2>();
        void Arc(Vector2 center, Vector2 radius, float from, float to, int sides)
        {
            for (int i = 0; i <= sides; i++)
            {
                float a = (from + (to - from) * i / sides) * MathF.PI / 180f;
                points.Add(center + radius * new Vector2(MathF.Cos(a), MathF.Sin(a)));
            }
        }
        switch (Shape)
        {
            case HullStampShape.Round:
                Arc(Vector2.Zero, new Vector2(w, h), 0f, 360f - 360f / RoundSides, RoundSides - 1);
                break;
            case HullStampShape.Arch:
                float top = MathF.Min(w, 2f * h);
                points.Add(new Vector2(-w, -h));
                points.Add(new Vector2(w, -h));
                Arc(new Vector2(0f, h - top), new Vector2(w, top), 0f, 180f, RoundSides / 2);
                break;
            default:
                float r = Math.Clamp(Corner, 0f, MathF.Min(w, h) * 0.98f);
                if (r < 0.005f) return [new(-w, -h), new(w, -h), new(w, h), new(-w, h)];
                for (int i = 0; i < 4; i++)
                {
                    var c = new Vector2(i is 0 or 3 ? w - r : r - w, i < 2 ? h - r : r - h);
                    Arc(c, new Vector2(r), i * 90f, i * 90f + 90f, CornerSides);
                }
                break;
        }
        // An arch as low as it is tall has the foot of its arc in its lower corners.
        for (int i = points.Count - 1; i >= 0 && points.Count > 3; i--)
            if (Vector2.DistanceSquared(points[i], points[(i + 1) % points.Count]) < 1e-8f) points.RemoveAt(i);
        return points;
    }
}
