namespace Asswipe.Shared.EntityEffects.Effects;

/// <summary>
/// The body breaks the fluid down: <see cref="Rate"/> of what there is goes each second (and <see cref="Into"/>, if set,
/// comes back as that fluid). Put it after the effects that should see the fluid first. Handled by BodyFluidSystem on
/// <see cref="Asswipe.Shared.Components.Body.MetabolizerComponent"/>.
/// </summary>
public sealed class Neutralize : EntityEffect<Neutralize>
{
    /// <summary>Share (0..1) of the fluid broken down per second.</summary>
    public float Rate { get; set; } = 0.2f;
    /// <summary>Fluid id it turns into (same volume), or empty.</summary>
    public string Into { get; set; } = string.Empty;
}

