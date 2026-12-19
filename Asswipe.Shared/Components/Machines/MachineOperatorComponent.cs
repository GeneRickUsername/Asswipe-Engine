using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>On a character while it operates a machine (added on entering, removed on leaving).</summary>
public struct MachineOperatorComponent : IComponent
{
    public Entity Machine;
}

