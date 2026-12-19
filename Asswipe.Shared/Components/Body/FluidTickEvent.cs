using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// Raised on an entity with <see cref="FluidContainersComponent"/> by FluidSystem after each fluid tick's container work
/// (reactions, absorption, leaks, production), for whatever else the entity does with its fluids (BodyFluidSystem).
/// </summary>
public record struct FluidTickEvent(float Dt, bool Dead);

