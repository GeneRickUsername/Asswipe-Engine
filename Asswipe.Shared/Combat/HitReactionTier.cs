using Asswipe.Shared.Components.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>What a hit does to the body, cheapest first.</summary>
public enum HitReactionTier : byte
{
    None = 0,
    /// <summary>Procedural spring rotation on the hit bone and a couple of parents. No physics.</summary>
    Flinch = 1,
    /// <summary>Whole-body active ragdoll, then get up.</summary>
    Knockdown = 3,
    /// <summary>Whole-body ragdoll with no muscle (death).</summary>
    Limp = 4
}

