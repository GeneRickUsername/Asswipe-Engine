using Silk.NET.Maths;

namespace Asswipe.Shared.Data.Gravity;

/// <summary>A world that pulls toward its center.</summary>
/// <param name="Strength">In g.</param>
/// <param name="Reach">How far from the center it pulls (m).</param>
public readonly record struct GravityPlanet(Vector3D<double> Center, float Strength, double Reach);
