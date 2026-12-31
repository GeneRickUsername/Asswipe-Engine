using System.Numerics;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Gravity;

/// <summary>
/// A machine part that makes gravity toward the bottom of a box (<c>- type: GravityPart</c>), as strong as the net it is on says:
/// 1 gives all of <see cref="Strength"/>. A low, wide box over the machine is a gravity platform.
/// </summary>
[NotReplicated]
public struct GravityPartComponent : IComponent
{
    /// <summary>The box, and where its middle is from the machine (m).</summary>
    public Vector3 Size = new(8f, 4f, 8f), Offset;
    /// <summary>In g.</summary>
    public float Strength = 1f;

    public GravityPartComponent() { }
}

/// <summary>On a machine whose <see cref="GravityBoxComponent"/> comes from a part in it, and goes when the part stops.</summary>
[NotReplicated]
public struct GravityMachineComponent : IComponent;
