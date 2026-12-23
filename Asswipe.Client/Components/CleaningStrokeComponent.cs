using Asswipe.Shared.Network;
using Silk.NET.Maths;

namespace Asswipe.Client.Components;

/// <summary>A body drawing a tool over a surface: where the hand that holds it should be.</summary>
[NotReplicated]
public struct CleaningStrokeComponent : IComponent
{
    public Entity Hand;
    public Vector3D<double> Target;
    /// <summary>0: the hand is where the animation has it, 1: at the target.</summary>
    public float Weight;
}
