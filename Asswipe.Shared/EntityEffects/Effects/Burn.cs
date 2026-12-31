namespace Asswipe.Shared.EntityEffects.Effects;

/// <summary>
/// Burns the skin: damage to each arm and leg, and pain, a second. Handled by BurnSystem on
/// <see cref="Asswipe.Shared.Components.Body.LimbConditionComponent"/> and <see cref="Asswipe.Shared.Components.Body.NerveComponent"/>.
/// </summary>
public sealed class Burn : EntityEffect<Burn>
{
    public float Damage { get; set; } = 5f;
    public float Pain { get; set; } = 20f;
}
