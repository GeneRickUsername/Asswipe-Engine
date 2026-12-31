using Asswipe.Shared.Data.Space;
using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Gravity;

/// <summary>
/// What moves loose things high over a world beside its own pull: the pulls of all other bodies, and that the world turns under
/// them. So they stay on the same orbit as the ship they came from. Down between the hills it is too little to matter.
/// </summary>
/// <param name="Slot">The space the world is in.</param>
/// <param name="Middle">Of the world.</param>
/// <param name="Top">How far from there the highest ground is (m). It only counts above that.</param>
/// <param name="ToSystem">From the axes of the space to those of the solar system.</param>
/// <param name="Spin">How the world turns, in the axes of the space (radians a second).</param>
public sealed record GravitySky(int Slot, Vector3D<double> Middle, double Top, Quaternion<double> ToSystem, Vector3D<double> Spin, OtherPulls Others)
{
    /// <summary>The pull of the others (m/s^2).</summary>
    public Vector3D<double> PullAt(in Vector3D<double> at) =>
        Vector3D.Transform(Others.At(Vector3D.Transform(at - Middle, ToSystem)), Quaternion<double>.Conjugate(ToSystem));

    /// <summary>What turning does to something that moves there (m/s^2).</summary>
    public Vector3D<double> AsideAt(in Vector3D<double> at, in Vector3D<double> velocity) =>
        Vector3D.Cross(Spin, velocity) * -2.0 - Vector3D.Cross(Spin, Vector3D.Cross(Spin, at - Middle));

    public bool Over(in Vector3D<double> at) => (at - Middle).LengthSquared > Top * Top;
}
