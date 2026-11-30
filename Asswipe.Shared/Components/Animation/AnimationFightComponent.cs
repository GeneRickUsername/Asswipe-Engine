using Asswipe.Shared.Definitions.Animation;

namespace Asswipe.Shared.Components.Animation;

public struct AnimationFightComponent : IComponent
{
    public string ActiveActionPoseName;
    public float Weight;          // Decays back toward 0 after strike/hit
    public float OvershootPeak;   // Extra follow-through factor (e.g., 0.2f)
    public float DecayRate;       // Units per second
    public PoseDefinition? TemporaryRecoveryPose; // Snapshot captured on hit or ragdoll exit
}

