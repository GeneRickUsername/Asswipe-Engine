namespace Asswipe.Shared.Data.Blocks;

/// <summary>What is outside a grid. It never changes, whatever flows or warms it.</summary>
/// <param name="Air">What 1 m^3 holds; empty in space.</param>
/// <param name="SpaceTemperature">Degrees Celsius that things out there radiate toward while there is no air.</param>
public readonly record struct Surroundings(GasMix Air, double SpaceTemperature);
