using System.Numerics;

namespace Asswipe.Shared.Events.Cars;

/// <summary>Raised on a person a car hits hard enough to throw them over. Everyone who sees it works that out alone.</summary>
/// <param name="Normal">Out of the car.</param>
/// <param name="Impact">How they came at the car, as if it had stood still (m/s).</param>
/// <param name="Flies">How they fly off (m/s).</param>
/// <param name="Handled">Someone made them fall. Otherwise they are only pushed.</param>
public record struct CarStruckPersonEvent(Entity Car, Vector3 Normal, Vector3 Impact, Vector3 Flies, bool Handled = false);

/// <summary>Raised on a thing that lies about, when a car knocks it away. Only where it is decided where things are.</summary>
/// <param name="Slot">The car's own space.</param>
/// <param name="Flies">m/s.</param>
public record struct CarStruckItemEvent(int Slot, Vector3 Flies);
