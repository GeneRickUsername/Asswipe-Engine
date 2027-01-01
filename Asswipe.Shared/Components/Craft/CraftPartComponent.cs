using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Craft;

/// <summary>
/// How a part of a saved craft hangs together (<c>- type: CraftPart</c>, written by the Factory Floor): what it is attached
/// to and which symmetry group it belongs to. Crafts saved without it still load; the tree is then worked out from where
/// the parts are.
/// </summary>
[NotReplicated]
public struct CraftPartComponent : IComponent
{
    /// <summary>Parent of the craft's one root part.</summary>
    public const int Root = 0;
    /// <summary>Parent of a part that is attached to nothing.</summary>
    public const int Loose = -1;

    /// <summary>Map uid of the part this one is attached to, <see cref="Root"/> or <see cref="Loose"/>.</summary>
    public int Parent = Loose;
    /// <summary>Parts placed together by symmetry share a group (0 = none).</summary>
    public int Group;
    /// <summary>Symmetry of the group: 0 single, 1 mirror, 2 to 4 radial by 3, 4 and 6.</summary>
    public int Symmetry;
    public int Slot;

    public CraftPartComponent() { }
}
