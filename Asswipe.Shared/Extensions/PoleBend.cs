using System.Numerics;

namespace Asswipe.Shared.Extensions;

internal static class PoleBend
{
    // The final two links form a triangle. Its altitude supplies a bend even
    // when the initial joint lies exactly on the root-to-target axis.
    public static void Seed(Span<Vector3> joints, ReadOnlySpan<float> lengths, Vector3 target, Vector3 pole)
    {
        int middle = joints.Length - 2;
        Vector3 start = joints[middle - 1];
        Vector3 reach = target - start;
        if (!FabrikSolver.TryNormalize(reach, out var axis)) return;
        Vector3 offset = pole - start;
        if (!FabrikSolver.TryNormalize(offset - axis * Vector3.Dot(offset, axis), out var bend)) return;

        float a = lengths[middle - 1], b = lengths[middle], d = reach.Length();
        if (d >= a + b || d <= MathF.Abs(a - b)) return;
        float along = (d * d + (a - b) * (a + b)) / (2f * d);
        float height = MathF.Sqrt(MathF.Max(0f, (a - along) * (a + along)));
        joints[middle] = start + axis * along + bend * height;
    }
}
