namespace Asswipe.Engine.Components;

public struct AnimationComponent : IComponent
{
    public string CurrentAnimationName;
    public float CurrentTime;
    public float PlaybackSpeed;
    public bool IsLooping;
}