namespace Asswipe.Shared.Data.Ground;

/// <summary>The ground somewhere on a planet.</summary>
/// <param name="Height">Over the planet's radius (m).</param>
/// <param name="Rain">From 0, a desert, to 1.</param>
/// <param name="Warmth">From 0, 150 degrees F below zero, to 1, 150 above.</param>
public readonly record struct GroundPoint(float Height, float Rain, float Warmth);
