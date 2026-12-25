using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Animation;

/// <summary>How far a rig is into its sitting pose (0..1), how fast that changes, and the height of the seat (m).</summary>
[NotReplicated]
public struct SitPoseStateComponent : IComponent
{
    public float Weight, Rate, Seat;
}
