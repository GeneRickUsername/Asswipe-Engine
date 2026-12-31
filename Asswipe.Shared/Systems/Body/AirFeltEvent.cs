using Asswipe.Shared.Data.Atmosphere;

namespace Asswipe.Shared.Systems.Body;

/// <summary>Raised on a body with every breath, by whoever runs the body.</summary>
/// <param name="Outside">The air around it.</param>
/// <param name="Breathed">The air its lungs get: the same, or that of the tank it wears.</param>
/// <param name="Seconds">Time since the last one.</param>
public record struct AirFeltEvent(Air Outside, Air Breathed, float Seconds);
