using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Machines;

/// <summary>On a character that is walking up to a machine to operate it, or to its board bay to work on that.</summary>
[NotReplicated]
public struct MachineApproachComponent : IComponent
{
    public Entity Machine;
    /// <summary>To its board bay, not its controls.</summary>
    public bool Board;
    /// <summary>The least way left so far (m), and how long (s) it has not got shorter.</summary>
    public float Nearest, Stuck;
    /// <summary>The move keys have been up since it began, so pressing one means to go somewhere else.</summary>
    public bool KeysUp;
    /// <summary>The side of the machine (-1 or 1 along its X) that turned out to be blocked, or 0.</summary>
    public int Avoid;

    public MachineApproachComponent() { Machine = Entity.Null; Nearest = float.MaxValue; }
}
