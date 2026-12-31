using System.Numerics;

namespace Asswipe.Client.Components;

/// <summary>On a body whose hands are on a machine's board bay: the hand moving the mount and the one holding the board.</summary>
[Asswipe.Shared.Network.NotReplicated]
public struct BayGripComponent : IComponent
{
    public Entity Machine = Entity.Null, MountHand = Entity.Null, BoardHand = Entity.Null;
    /// <summary>How far right of the mount's middle it is held, and where on the board.</summary>
    public float MountAt;
    public Vector2 BoardAt;

    public BayGripComponent() { }
}
