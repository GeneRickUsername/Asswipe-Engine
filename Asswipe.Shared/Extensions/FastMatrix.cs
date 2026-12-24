using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using Silk.NET.Maths;

namespace Asswipe.Shared.Extensions;

/// <summary>
/// Matrix products for skeletons, which take thousands of them a frame. Silk's own multiply goes through generic numbers one
/// at a time; this adds and multiplies the same numbers in the same order four at a time, so the result is the same to the last bit.
/// </summary>
public static class FastMatrix
{
    /// <summary><paramref name="a"/> * <paramref name="b"/> (row vectors: a first, then b).</summary>
    public static Matrix4X4<double> Multiply(in Matrix4X4<double> a, in Matrix4X4<double> b)
    {
        Unsafe.SkipInit(out Matrix4X4<double> result);
        ref double from = ref Unsafe.As<Matrix4X4<double>, double>(ref Unsafe.AsRef(in a));
        ref double by = ref Unsafe.As<Matrix4X4<double>, double>(ref Unsafe.AsRef(in b));
        ref double to = ref Unsafe.As<Matrix4X4<double>, double>(ref result);
        var x = Vector256.LoadUnsafe(ref by);
        var y = Vector256.LoadUnsafe(ref by, 4);
        var z = Vector256.LoadUnsafe(ref by, 8);
        var w = Vector256.LoadUnsafe(ref by, 12);
        for (nuint row = 0; row < 16; row += 4)
            (x * Unsafe.Add(ref from, row) + y * Unsafe.Add(ref from, row + 1) + z * Unsafe.Add(ref from, row + 2) + w * Unsafe.Add(ref from, row + 3))
                .StoreUnsafe(ref to, row);
        return result;
    }
}
