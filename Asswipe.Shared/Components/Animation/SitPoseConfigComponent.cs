using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Animation;

/// <summary>How a rig looks in a chair (<c>- type: SitPoseConfig</c>). The values written here are the fallbacks when a prototype leaves a field out.</summary>
public struct SitPoseConfigComponent : IComponent
{
    public ProtoId<PosePrototype> Pose = "Sit";
    /// <summary>How high (m) over the seat the hips are.</summary>
    public float HipsOver = 0.11f;
    /// <summary>How fast it goes into the pose and out of it (Hz).</summary>
    public float Frequency = 1.4f;

    public SitPoseConfigComponent() { }
}
