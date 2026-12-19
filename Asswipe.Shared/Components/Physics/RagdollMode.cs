using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Physics;

/// <summary>What drives a rig's bones this frame.</summary>
public enum RagdollMode : byte
{
    /// <summary>Animation/IK only. No physics bodies exist (hits are tested analytically against the bone colliders).</summary>
    Animated = 0,
    /// <summary>One limb or spine chain is simulated with strong muscles towards the animation; the rest stays animated.</summary>
    Partial = 1,
    /// <summary>Whole skeleton simulated; joint motors track the animated pose with <see cref="RagdollComponent.Muscle"/> strength.</summary>
    Active = 2,
    /// <summary>Whole skeleton simulated with no muscle (death, knockout).</summary>
    Limp = 3
}

