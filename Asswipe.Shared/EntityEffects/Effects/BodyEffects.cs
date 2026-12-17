namespace Asswipe.Shared.EntityEffects.Effects;

/// <summary>
/// The body makes blood from this fluid while it is short of blood (nutrients in the bloodstream). Handled by FluidSystem
/// on <see cref="Asswipe.Shared.Components.Body.FluidContainersComponent"/>: up to <see cref="Rate"/> litres per second
/// of deoxygenated blood go into the container the fluid is in (and into CirculationComponent's blood), as far as this fluid
/// (<see cref="PerLitre"/> litres per litre of blood) and the other fluids it needs (<see cref="Requires"/>) last.
/// The body's own reserves add <c>reserveBloodRegen</c> on top, fed or not.
/// </summary>
public sealed class RegenerateBlood : EntityEffect<RegenerateBlood>
{
    /// <summary>Litres of blood per second at most.</summary>
    public float Rate { get; set; } = 0.0015f;
    /// <summary>Litres of this fluid used per litre of blood.</summary>
    public float PerLitre { get; set; } = 0.05f;
    /// <summary>Other fluid id → litres of it used per litre of blood (from the same container).</summary>
    public Dictionary<string, float> Requires { get; set; } = new();
    /// <summary>The fluid made.</summary>
    public string Product { get; set; } = "DeoxygenatedBlood";
}

/// <summary>
/// Heals hurt limbs and organs (not destroyed ones) with this fluid (nutrients in the blood), as far as the blood's oxygen
/// lets them. Handled by FluidSystem on <see cref="Asswipe.Shared.Components.Body.BodyComponent"/>: <see cref="Rate"/>
/// points per second shared evenly over what is hurt, using <see cref="PerPoint"/> litres of the fluid per point healed.
/// </summary>
public sealed class HealBody : EntityEffect<HealBody>
{
    /// <summary>Damage healed per second, over everything hurt.</summary>
    public float Rate { get; set; } = 0.3f;
    /// <summary>Litres of this fluid used per point healed.</summary>
    public float PerPoint { get; set; } = 0.0005f;
    /// <summary>Scale by the blood's oxygen (CirculationComponent.Oxygen): starved tissue heals slower.</summary>
    public bool NeedsOxygen { get; set; } = true;
}
