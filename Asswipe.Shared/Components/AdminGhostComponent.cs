using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components;

/// <summary>
/// The admin ghost (<c>aghost</c>): a flying camera with two floating hands that reach anywhere and a 10 by 10 bag.
/// </summary>
[NotReplicated]
public struct AdminGhostComponent : IComponent
{
    public Entity Bag, LeftHand, RightHand, LeftGlove, RightGlove;
}
