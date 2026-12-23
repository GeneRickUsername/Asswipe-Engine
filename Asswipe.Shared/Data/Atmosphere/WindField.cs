using Silk.NET.Maths;
using System.Numerics;

namespace Asswipe.Shared.Data.Atmosphere;

/// <summary>All the wind there is. Never changes once made, so that any thread may ask.</summary>
/// <param name="grip">How hard the air takes hold: m^2 for each kg of a body, with the shape of it.</param>
/// <param name="least">Below this it counts as still (m/s).</param>
public sealed class WindField(IEnumerable<WindSource> sources, float grip, float least)
{
    public static readonly WindField Still = new([], 0f, 0f);

    private readonly WindSource[] _sources = sources.ToArray();

    public bool Any => _sources.Length > 0;

    /// <summary>The wind (m/s) and the density of the air (kg/m^3) at a point. The strongest opening decides.</summary>
    public Vector3 At(in Vector3D<double> point, out float density)
    {
        Vector3 wind = Vector3.Zero;
        density = 0f;
        float strongest = least * least;
        foreach (ref readonly var source in _sources.AsSpan())
        {
            Vector3 here = source.WindAt(point);
            if (here.LengthSquared() is var strength && strength <= strongest) continue;
            (wind, strongest, density) = (here, strength, source.Density);
        }
        return wind;
    }

    /// <summary>What the wind does to something there that moves already (m/s^2).</summary>
    public Vector3 PushAt(in Vector3D<double> point, Vector3 velocity)
    {
        if (_sources.Length == 0) return Vector3.Zero;
        Vector3 wind = At(point, out float density);
        if (wind == Vector3.Zero) return Vector3.Zero;
        Vector3 past = wind - velocity;
        return past * (past.Length() * 0.5f * density * grip);
    }
}
