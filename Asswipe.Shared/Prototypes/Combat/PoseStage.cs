using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>What a pose graph node is.</summary>
public enum PoseStage : byte
{
    /// <summary>A blow: the move into it is the hit window.</summary>
    Strike = 0,
    /// <summary>The stance it fights from and comes back to.</summary>
    Guard,
    /// <summary>A loading pose: it carries on into the first strike in its pool by itself.</summary>
    Windup,
    /// <summary>A pose the body recovers into after a blow (held, then back to the guard unless something is pressed).</summary>
    Recovery,
    /// <summary>
    /// A block: the pose a limb takes to meet a blow coming in at its <see cref="AttackDefinition.Height"/> (High, Mid or
    /// Low) with its <see cref="AttackDefinition.Limb"/>. Never pressed into: the defence picks the best one for where the
    /// blow is going (CombatActionSystem.Blocks), and a blow that binds on it is pushed off the way its
    /// <see cref="AttackDefinition.Deflect"/> says.
    /// </summary>
    Block,
}

