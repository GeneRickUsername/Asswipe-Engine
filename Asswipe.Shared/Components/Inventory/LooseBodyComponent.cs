using System.Numerics;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>On an item: let go, it tumbles as a rigid box of this size (m) and mass (kg) instead of settling flat (<c>- type: LooseBody</c>).</summary>
[NotReplicated]
public struct LooseBodyComponent : IComponent
{
    public Vector3 Dimensions;
    public float Mass;
}
