using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Animation;

public struct AnimationSneakComponent : IComponent
{
    public bool IsSneaking;
    public ProtoId<PosePrototype> SneakPose;
    public float Weight;          // Can exceed 1.0f briefly for crouch-drop overshoot
    public float Velocity;        // Spring velocity for overshoot settle
    public float Stiffness;       // e.g., 140f
    public float Damping;         // e.g., 16f
}
