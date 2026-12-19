using Asswipe.Shared.Components.Body;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.EntityEffects;

/// <summary>A test an effect makes before it applies (<see cref="EntityEffect.Conditions"/>).</summary>
[YamlPolymorphic]
public abstract class EntityEffectCondition
{
    /// <summary>Applies when the test fails instead.</summary>
    public bool Inverted { get; set; }

    public bool Holds(in EntityEffectArgs args) => Test(args) != Inverted;

    protected abstract bool Test(in EntityEffectArgs args);
}

