using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Space;

/// <summary>
/// A place counted from the middle of a planet, a moon or the sun, along its own axes, which turn with it. The level above a space:
/// two places on one planet stay as near each other as they are, however far the planet is from the sun.
/// </summary>
/// <param name="Body">Its number in the <see cref="SolarSystem"/>.</param>
/// <param name="At">Metres.</param>
public readonly record struct BodyPlace(int Body, Vector3D<double> At);
