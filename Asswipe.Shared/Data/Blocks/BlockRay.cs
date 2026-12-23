using System.Numerics;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Data.Blocks;

/// <summary>Ray casts through a grid that only look at the cells the ray crosses.</summary>
public static class BlockRay
{
    /// <summary>
    /// All in the grid's coordinates; <paramref name="dir"/> is a unit vector. With <paramref name="shutDoors"/> an open door is hit
    /// where it stands when shut, so that it can be pointed at.
    /// </summary>
    public static bool Cast(BlockGrid grid, BlockCatalog catalog, Vector3 origin, Vector3 dir, float maxDistance, out float distance, out Vector3 normal, out BlockCell cell, bool shutDoors = false)
    {
        distance = 0f;
        normal = Vector3.Zero;
        cell = default;
        if (grid.Chunks.Count == 0) return false;

        var (min, end) = grid.Bounds();
        if (!Clip(origin, dir, min.Corner, end.Corner, maxDistance, out float t, out float exit)) return false;

        Vector3 start = origin + dir * t;
        int[] at = [Start(start.X, min.X, end.X), Start(start.Y, min.Y, end.Y), Start(start.Z, min.Z, end.Z)];
        int[] step = [Math.Sign(dir.X), Math.Sign(dir.Y), Math.Sign(dir.Z)];
        // Where the ray leaves the current cell on each axis, and how much further each cell takes.
        Span<float> next = stackalloc float[3];
        Span<float> per = stackalloc float[3];
        for (int i = 0; i < 3; i++)
        {
            per[i] = step[i] == 0 ? float.PositiveInfinity : MathF.Abs(1f / dir[i]);
            next[i] = step[i] == 0 ? float.PositiveInfinity : (at[i] + (step[i] > 0 ? 1 : 0) - origin[i]) / dir[i];
        }

        while (t <= exit)
        {
            cell = new BlockCell(at[0], at[1], at[2]);
            var block = grid[cell];
            if (!block.IsEmpty)
            {
                float best = maxDistance;
                bool hit = false;
                var shape = shutDoors && block.Open ? catalog.ShapeOf(grid, block.WithOpen(false), grid.DetailAt(cell)) : catalog.ShapeAt(grid, cell);
                foreach (var box in shape.Boxes)
                {
                    if (!box.Collide) continue;
                    Vector3 center = cell.Corner + (box.Min + box.Max) * 0.5f;
                    if (!MapMath.RayBox(origin, dir, center, Quaternion.Identity, (box.Max - box.Min) * 0.5f, best, out float d, out Vector3 n)) continue;
                    best = distance = d;
                    normal = n;
                    hit = true;
                }
                if (hit) return true;
            }
            int axis = next[0] <= next[1] && next[0] <= next[2] ? 0 : next[1] <= next[2] ? 1 : 2;
            t = next[axis];
            next[axis] += per[axis];
            at[axis] += step[axis];
        }
        return false;
    }

    private static int Start(float at, int min, int end) => Math.Clamp((int)MathF.Floor(at), min, end - 1);

    private static bool Clip(Vector3 origin, Vector3 dir, Vector3 min, Vector3 max, float maxDistance, out float enter, out float exit)
    {
        enter = 0f;
        exit = maxDistance;
        for (int i = 0; i < 3; i++)
        {
            if (MathF.Abs(dir[i]) < 1e-8f)
            {
                if (origin[i] < min[i] || origin[i] > max[i]) return false;
                continue;
            }
            float a = (min[i] - origin[i]) / dir[i], b = (max[i] - origin[i]) / dir[i];
            enter = MathF.Max(enter, MathF.Min(a, b));
            exit = MathF.Min(exit, MathF.Max(a, b));
        }
        return enter <= exit;
    }
}
