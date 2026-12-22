using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components;

/// <summary>Any ghost (<c>ghost</c>, <c>aghost</c>): a player with no body, flying.</summary>
[NotReplicated]
public struct GhostComponent : IComponent;

/// <summary>The admin ghost (<c>aghost</c>): a ghost with a 10 by 10 bag and <see cref="GhostHandsComponent"/>.</summary>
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

/// <summary>A player is in control of this entity (the <c>possess</c> command). Its AI, if it has one, waits.</summary>
[NotReplicated]
public struct PossessedComponent : IComponent;

/// <summary>A helper that only draws something (a glove, a pixel): <c>possess</c> passes over it.</summary>
[NotReplicated]
public struct NotPossessableComponent : IComponent;
