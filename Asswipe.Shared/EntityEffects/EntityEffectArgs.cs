using Asswipe.Shared.Components.Body;

namespace Asswipe.Shared.EntityEffects;

/// <summary>
/// What an effect is applied with. From a fluid: the container it is in, the fluid and how much of it there is.
/// <see cref="Scale"/> multiplies rates (the seconds of the fluid tick); 1 for a one-off.
/// <see cref="Temperature"/> (C) and <see cref="Pressure"/> (kPa) are those where it happens; inside a body unless said otherwise.
/// </summary>
public readonly record struct EntityEffectArgs(Entity Target, float Scale = 1f, FluidContainer? Container = null, string? Fluid = null, float Quantity = 0f,
    float Temperature = 37f, float Pressure = 101.325f)
{
    /// <summary>Litres of <see cref="Fluid"/> left in <see cref="Container"/> now (handlers before this one may have used some).</summary>
    public float Available => Container != null && Fluid != null ? Container.Get(Fluid) : Quantity;
}

