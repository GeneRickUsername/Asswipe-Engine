using System.Numerics;

namespace Asswipe.Shared.Definitions.Animation;

public sealed class AnimationGraphNode
{
    public string PoseName = string.Empty;
    public float PhaseSpeed = 1.0f;
    public List<AnimationGraphTransition> Transitions = new();
}

