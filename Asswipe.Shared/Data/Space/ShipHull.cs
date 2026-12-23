using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Space;

/// <summary>The box round a ship, in its own axes from its middle: who is in it is aboard.</summary>
public readonly record struct ShipHull(Vector3 Center, Vector3 Half)
{
    public float Volume => 8f * Half.X * Half.Y * Half.Z;

    /// <param name="margin">Metres the box is bigger by.</param>
    public bool Holds(in Vector3D<double> point, double margin = 0.0)
    {
        var off = point - Center.ToDouble();
        return Math.Abs(off.X) < Half.X + margin && Math.Abs(off.Y) < Half.Y + margin && Math.Abs(off.Z) < Half.Z + margin;
    }

    /// <summary>Whether a line comes through the box, or as good as touches it.</summary>
    public bool Meets(Vector3 origin, Vector3 direction, float length)
    {
        const float skin = 0.1f;
        float from = 0f, to = length;
        for (int axis = 0; axis < 3; axis++)
        {
            float off = origin[axis] - Center[axis], half = Half[axis] + skin;
            if (MathF.Abs(direction[axis]) < 1e-9f) { if (MathF.Abs(off) > half) return false; continue; }
            float a = (-half - off) / direction[axis], b = (half - off) / direction[axis];
            from = MathF.Max(from, MathF.Min(a, b));
            to = MathF.Min(to, MathF.Max(a, b));
        }
        return from <= to;
    }

    /// <summary>Points spread over the sides that face the way it moves, a few on each edge.</summary>
    public IEnumerable<Vector3> Facing(Vector3 way, int each)
    {
        for (int axis = 0; axis < 3; axis++)
        {
            if (MathF.Abs(way[axis]) < 1e-3f) continue;
            for (int i = 0; i < each; i++)
            for (int j = 0; j < each; j++)
            {
                Vector3 at = Half;
                at[axis] *= MathF.Sign(way[axis]);
                at[(axis + 1) % 3] *= 2f * i / (each - 1) - 1f;
                at[(axis + 2) % 3] *= 2f * j / (each - 1) - 1f;
                yield return Center + at;
            }
        }
    }
}
