using Asswipe.Shared.Animation;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Definitions.Animation;

public sealed class AnimationGraphTransition
{
    public ProtoId<PosePrototype> TargetPose;
    public string Trigger = string.Empty;
    public float BlendDuration = 0.15f;

    /// <summary>Use <see cref="Blend"/> instead of the component's TransitionBlend for this transition.</summary>
    public bool OverrideBlend;
    public PoseBlendSettings Blend = new();
}
