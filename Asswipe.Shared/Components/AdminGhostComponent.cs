using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components;

/// <summary>The admin ghost (<c>aghost</c>): a flying ghost with a 10 by 10 bag and <see cref="GhostHandsComponent"/>.</summary>
[NotReplicated]
public struct AdminGhostComponent : IComponent
{
    public Entity Bag;
}

/// <summary>Floating ghost hands: what lets a ghost touch the world. A ghost without this can only look.</summary>
[NotReplicated]
public struct GhostHandsComponent : IComponent
{
    public Entity LeftHand, RightHand, LeftGlove, RightGlove;
}
