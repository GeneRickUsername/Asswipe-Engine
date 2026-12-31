using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Machines;

/// <summary>On a character that is at a machine's board bay, seeing it close up, to work on what is in it.</summary>
[NotReplicated]
public struct BoardWorkerComponent : IComponent
{
    public Entity Machine;
    /// <summary>The move keys have been up since it began, so pressing one means to leave.</summary>
    public bool KeysUp;

    public BoardWorkerComponent() { Machine = Entity.Null; }
}
