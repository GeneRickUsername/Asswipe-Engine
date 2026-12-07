using Asswipe.Shared.Animation;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Animation;

public struct AnimationFightComponent : IComponent
{
    public ProtoId<PosePrototype> ActiveActionPose;
    public float Weight;          // Decays back toward 0 after strike/hit
    public float OvershootPeak;   // Extra follow-through factor (e.g., 0.2f)
    public float DecayRate;       // Units per second

    /// <summary>Snapshot captured on hit or ragdoll exit (see AnimationEvaluationSystem.CaptureCurrentSnapshot).</summary>
    [YamlDotNet.Serialization.YamlIgnore] public CompiledPose? TemporaryRecoveryPose;
}
