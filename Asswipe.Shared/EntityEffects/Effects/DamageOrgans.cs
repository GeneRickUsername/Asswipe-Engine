using Asswipe.Shared.Components.Body;
namespace Asswipe.Shared.EntityEffects.Effects;

/// <summary>
/// Eats at the organs while the fluid is there (acid in the blood): <see cref="PerLitre"/> damage per litre per second,
/// shared evenly over the organs that aren't destroyed (only those of <see cref="Kinds"/>, if any are listed). Handled by
/// BodyFluidSystem on <see cref="Asswipe.Shared.Components.Body.BodyComponent"/>.
/// </summary>
public sealed class DamageOrgans : EntityEffect<DamageOrgans>
{
    public float PerLitre { get; set; } = 10f;
    public List<OrganKind> Kinds { get; set; } = new();
}

