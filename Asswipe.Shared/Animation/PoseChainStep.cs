using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Animation;

/// <summary>
/// One link of a pose chain: a pose and the time it takes to <em>travel</em> to it from the step before. Every step carries
/// its own <see cref="Duration"/>, so a chain can wind up slowly for 2 s and strike in 0.5 s, instead of every transition
/// sharing one length. Attack chains (<see cref="AttackPoseStep"/>), maneuver chains (<see cref="PoseChainPrototype"/>)
/// and the Animation Editor's sequencer all use this.
/// </summary>
public class PoseChainStep
{
    public ProtoId<PosePrototype> Pose = default;
    /// <summary>Seconds to travel from the previous pose (or the incoming pose, for the first step) into this one.</summary>
    public float Duration = 0.2f;
    /// <summary>Seconds to hold this pose after reaching it.</summary>
    public float Hold = 0f;
    public StepEase Ease = StepEase.Smooth;
    /// <summary>Blend weight of this pose over what is underneath (a light jab can drive the arms only partly).</summary>
    public float Weight = 1f;

    [YamlIgnore] public float Length => MathF.Max(0f, Duration) + MathF.Max(0f, Hold);
}

