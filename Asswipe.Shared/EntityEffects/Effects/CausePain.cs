namespace Asswipe.Shared.EntityEffects.Effects;

/// <summary>
/// Hurts while the fluid is there (acid in the blood): <see cref="PerLitre"/> pain per litre per second. Handled by
/// BodyFluidSystem on <see cref="Asswipe.Shared.Components.Body.NerveComponent"/>.
/// </summary>
public sealed class CausePain : EntityEffect<CausePain>
{
    public float PerLitre { get; set; } = 100f;
}

