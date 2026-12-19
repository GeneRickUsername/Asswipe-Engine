using Asswipe.Shared.Components.Combat;

namespace Asswipe.Shared.Combat;

public readonly record struct HitReactionDecision(HitReactionTier Tier, float EffectiveImpulse, int ChainDepth, float Muscle);

