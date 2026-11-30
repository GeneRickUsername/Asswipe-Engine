namespace Asswipe.Shared.Components.Animation;

public struct AnimationMoveComponent : IComponent
{
    public float CurrentSpeed;
    public float WalkSpeed;
    public float RunSpeed;
    public string WalkPoseA;
    public string WalkPoseB;
    public string RunPoseA;
    public string RunPoseB;
    public float StrideFrequency;
}

