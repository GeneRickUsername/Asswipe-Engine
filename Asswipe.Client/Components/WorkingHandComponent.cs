using Asswipe.Shared.Network;
using Silk.NET.Maths;

namespace Asswipe.Client.Components;

/// <summary>A body working at a place with its hand: drawing a mop over a floor, or building. Set through <c>WorkingHandSystem.Reach</c>.</summary>
[NotReplicated]
public struct WorkingHandComponent : IComponent
{
    public Entity Hand;
    /// <summary>Where the hand should be.</summary>
    public Vector3D<double> Target;
    /// <summary>0: the hand is where the animation has it, 1: at the target.</summary>
    public float Weight;
    /// <summary>Something asked for it this frame.</summary>
    public bool Wanted;
}
