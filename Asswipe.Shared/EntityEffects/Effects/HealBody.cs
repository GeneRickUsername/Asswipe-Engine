namespace Asswipe.Shared.EntityEffects.Effects;

/// <summary>
/// Heals hurt limbs and organs (not destroyed ones) with this fluid (nutrients in the blood), as far as the blood's oxygen
/// lets them. Handled by BodyFluidSystem on <see cref="Asswipe.Shared.Components.Body.BodyComponent"/>: <see cref="Rate"/>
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

