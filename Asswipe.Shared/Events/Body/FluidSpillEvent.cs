using Asswipe.Shared.Components.Body;

namespace Asswipe.Shared.Events.Body;

/// <summary>
/// A body gave some fluid up to the outside, from an organ (the liver spilling the toxins it filtered out, until the urinary
/// system takes them). Whoever draws fluids (the client's particles and puddles) shows it with the fluid's own look
/// (<see cref="Asswipe.Shared.Prototypes.Body.FluidPrototype"/> colour, density, film thickness); nothing else listens.
/// </summary>
public record struct FluidSpillEvent(Entity Owner, Entity Organ, string Fluid, float Litres);
