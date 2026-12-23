using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Machines;

/// <summary>On a machine (<c>- type: MachineHooks</c>): the nets between its board and what the machine itself does.</summary>
[NotReplicated]
public struct MachineHooksComponent : IComponent
{
    /// <summary>What the machine tells its board.</summary>
    public Dictionary<string, float> Gives = new();
    /// <summary>What it listens to.</summary>
    public List<string> Takes = new();

    public MachineHooksComponent() { }
}
