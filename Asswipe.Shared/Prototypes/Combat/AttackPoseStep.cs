using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// One link of an attack's pose chain: a <see cref="PoseChainStep"/> (pose, its own travel duration, hold, ease, weight)
/// plus the attack-only fields.
/// </summary>
public sealed class AttackPoseStep : PoseChainStep
{
    /// <summary>Optional leg pose for this step. When set, <see cref="PoseChainStep.Pose"/> drives the upper body and this drives the legs.</summary>
    public ProtoId<PosePrototype> Legs = default;
    public AttackBody Body = AttackBody.Full;
    /// <summary>This step is part of the active window: the limb sweep checks for hits while it plays.</summary>
    public bool Strike = false;
}

