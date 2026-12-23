namespace Asswipe.Shared.Components.Machines;

/// <summary>The levels a machine's indicators show, by indicator index. Written where the board runs and replicated.</summary>
public struct MachineIndicatorStateComponent : IComponent
{
    public List<float> Levels;
    /// <summary>Goes up when a level changes.</summary>
    public int Version;
}
