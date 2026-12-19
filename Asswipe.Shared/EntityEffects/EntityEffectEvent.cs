using Asswipe.Shared.Components.Body;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.EntityEffects;

/// <summary>Raised (directed) on an effect's target when it applies: the effect's data and what it was applied with.</summary>
public struct EntityEffectEvent<T>(T effect, EntityEffectArgs args) where T : EntityEffect<T>
{
    public readonly T Effect = effect;
    public readonly EntityEffectArgs Args = args;
}

