namespace Asswipe.Shared.Components.Machines;

/// <summary>The server's control values of a machine, by control index, replicated on the machine.</summary>
public struct MachineStateComponent : IComponent
{
    public List<float> Values;
}
