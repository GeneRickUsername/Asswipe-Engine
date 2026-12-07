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

/// <summary>
/// Gives a rig root (the entity with the skeleton) a ragdoll from a <see cref="RagdollProfilePrototype"/>. Bodies are only
/// created while <see cref="Mode"/> is not <see cref="RagdollMode.Animated"/>; RagdollSystem owns them.
/// </summary>
public struct RagdollComponent : IComponent
{
    public ProtoId<RagdollProfilePrototype> Profile;

    /// <summary>Muscle strength used by <see cref="RagdollMode.Active"/> (0 = limp .. 1 = holds the animated pose firmly).</summary>
    public float Muscle;

    /// <summary>Extra strength of the upright-keeping servo on the root body in Active mode (Overgrowth-style balance), 0..1.</summary>
    public float Balance;

    /// <summary>Global multiplier on joint motor torque (heavy armored foes > 1, squishy bugs &lt; 1).</summary>
    public float StrengthScale;

    [YamlIgnore] public RagdollMode Mode;

    /// <summary>0 = pure animation .. 1 = bones fully follow the simulated bodies (ramps on enter/exit).</summary>
    [YamlIgnore] public float PhysicsWeight;

    /// <summary>Seconds left before a partial reaction ends (Partial only).</summary>
    [YamlIgnore] public float PartialTimeLeft;

    /// <summary>Seconds spent in the current mode.</summary>
    [YamlIgnore] public float ModeTime;

    public RagdollComponent()
    {
        Profile = default;
        Muscle = 0.6f;
        Balance = 0.5f;
        StrengthScale = 1f;
        Mode = RagdollMode.Animated;
        PhysicsWeight = 0f;
        PartialTimeLeft = 0f;
        ModeTime = 0f;
    }
}
