using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Data.Ground;
using Asswipe.Shared.Data.Ocean;
using Silk.NET.Maths;

namespace Asswipe.Shared.Systems.Ocean;

/// <summary>One sea with the ground under it. Ways are from the middle of the planet, one long, along its axes.</summary>
/// <param name="Level">From the middle of the planet to the still water (m).</param>
/// <param name="Radius">Of the planet (m).</param>
/// <param name="Time">What time the waves are asked for (s). They are only worked out once someone asks how high they are.</param>
public readonly record struct SeaShape(Entity Planet, PlanetFrame Frame, PlanetGround Ground, WaveGrid Waves, double Level, double Radius, float Choppiness, double Time)
{
    public Vector3D<double> WayTo(in Vector3D<double> at) => Vector3D.Normalize(Frame.In(at));

    /// <summary>How deep the still water is (m). Under 0 it is land.</summary>
    public float Depth(in Vector3D<double> way) => (float)(Level - Radius - Ground.HeightOf(way));

    /// <summary>How high the water is now over the still sea (m), as if it were that deep.</summary>
    public float Height(in Vector3D<double> way, float depth)
    {
        Waves.MoveTo(Time);
        return SeaHeight.At(Waves, way, Level, depth, Choppiness, out _);
    }

    /// <summary>The place in the world that far over the still sea (m).</summary>
    public Vector3D<double> Place(in Vector3D<double> way, double over) => Frame.Out(way * (Level + over));

    /// <summary>The way to where one gets from another by going <paramref name="metres"/> along <paramref name="aside"/>, which is square to it.</summary>
    public Vector3D<double> Along(in Vector3D<double> way, in Vector3D<double> aside, double metres) => Vector3D.Normalize(way + aside * (metres / Level));
}
