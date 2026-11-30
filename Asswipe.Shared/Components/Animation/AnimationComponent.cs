namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// Runtime ECS component driving pose-to-pose transitions and evaluation.
/// </summary>
public struct AnimationComponent : IComponent
{
    public string GraphId;
    public string CurrentPoseName;
    public string TargetPoseName;
    public float BlendAlpha;      // 0 = CurrentPose, 1 = TargetPose
    public float BlendDuration;   // Seconds
    public float Phase;           // Normalized or continuous phase/time
    public bool IsPlaying;
    public string? PendingTrigger;
}

