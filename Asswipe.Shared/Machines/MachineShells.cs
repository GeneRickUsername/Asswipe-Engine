using System.Numerics;
using Asswipe.Shared.Components.Machines;

namespace Asswipe.Shared.Machines;

/// <summary>Where things are on the front of a <see cref="MachineShellComponent"/>.</summary>
public static class MachineShells
{
    /// <summary>The first point (machine's space) a line meets the shell in.</summary>
    public static bool Hit(in MachineShellComponent shell, Vector3 origin, Vector3 dir, out Vector3 point, out float distance)
    {
        float from = 0f, to = float.PositiveInfinity;
        for (int i = 0; i < 3; i++)
        {
            if (MathF.Abs(dir[i]) < 1e-6f)
            {
                if (origin[i] < shell.Min[i] || origin[i] > shell.Max[i]) { point = default; distance = 0f; return false; }
                continue;
            }
            float a = (shell.Min[i] - origin[i]) / dir[i], b = (shell.Max[i] - origin[i]) / dir[i];
            (from, to) = (MathF.Max(from, MathF.Min(a, b)), MathF.Min(to, MathF.Max(a, b)));
        }
        point = origin + dir * from;
        distance = from;
        return from <= to;
    }

    /// <summary>A point's place on the front, or null when it is on another side.</summary>
    public static Vector2? OnFront(in MachineShellComponent shell, Vector3 point) =>
        MathF.Abs(point.Z - shell.Max.Z) <= 0.02f && point.X >= shell.Min.X && point.X <= shell.Max.X && point.Y >= shell.Min.Y && point.Y <= shell.Max.Y
            ? new Vector2(point.X, point.Y) : null;

    /// <summary>The hole at a place, or -1.</summary>
    public static int HoleAt(in MachineShellComponent shell, Vector2 at)
    {
        int found = -1;
        float best = shell.Apart * 0.5f;
        for (int i = 0; i < (shell.Fittings?.Count ?? 0); i++)
        {
            float distance = Vector2.Distance(shell.Fittings![i].At, at);
            if (distance <= best) (found, best) = (i, distance);
        }
        return found;
    }

    /// <summary>Whether there is room for a hole.</summary>
    public static bool Room(in MachineShellComponent shell, Vector2 at)
    {
        if (at.X < shell.PanelMin.X || at.Y < shell.PanelMin.Y || at.X > shell.PanelMax.X || at.Y > shell.PanelMax.Y) return false;
        float apart = shell.Apart;
        return shell.Fittings?.All(f => Vector2.Distance(f.At, at) >= apart) ?? true;
    }
}
