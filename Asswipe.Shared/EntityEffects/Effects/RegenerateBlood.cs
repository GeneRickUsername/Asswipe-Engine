namespace Asswipe.Shared.EntityEffects.Effects;

/// <summary>
/// The body makes blood from this fluid while it is short of blood (nutrients in the bloodstream). Handled by
/// BodyFluidSystem on <see cref="Asswipe.Shared.Components.Body.BloodstreamComponent"/>: up to <see cref="Rate"/> litres per
/// second of deoxygenated blood go into the bloodstream (and into CirculationComponent's blood), as far as this fluid
/// (<see cref="PerLitre"/> litres per litre of blood) and the other fluids it needs (<see cref="Requires"/>) last.
/// The body's own reserves add <c>reserveBloodRegen</c> on top, fed or not.
/// </summary>
public sealed class RegenerateBlood : EntityEffect<RegenerateBlood>
{
    /// <summary>Litres of blood per second at most.</summary>
    public float Rate { get; set; } = 0.0015f;
    /// <summary>Litres of this fluid used per litre of blood.</summary>
    public float PerLitre { get; set; } = 0.05f;
    /// <summary>Other fluid id â†’ litres of it used per litre of blood (from the same container).</summary>
    public Dictionary<string, float> Requires { get; set; } = new();
    /// <summary>The fluid made.</summary>
    public string Product { get; set; } = "DeoxygenatedBlood";
}

