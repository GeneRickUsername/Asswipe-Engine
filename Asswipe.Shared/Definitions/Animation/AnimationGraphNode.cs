using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Definitions.Animation;

public sealed class AnimationGraphNode
{
    public ProtoId<PosePrototype> Pose;
    public float PhaseSpeed = 1.0f;
    public List<AnimationGraphTransition> Transitions = new();
}
