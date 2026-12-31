using Silk.NET.Maths;

namespace Asswipe.Shared.Events.Space;

/// <summary>Raised on a ship for someone in its box, before they come aboard and as long as they are. Client and server have to answer the same.</summary>
/// <param name="Feet">In the ship's own space.</param>
/// <param name="Aboard">They are already.</param>
/// <param name="Cancelled">They belong to the space around it.</param>
public record struct ShipCarriesEvent(Entity Who, Vector3D<double> Feet, bool Aboard, bool Cancelled = false);
