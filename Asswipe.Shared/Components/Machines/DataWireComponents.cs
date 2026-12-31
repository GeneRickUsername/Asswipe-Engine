using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

public enum DataPortMode : byte { Send, Receive, Bidirectional }

/// <summary>
/// Wired data bus port (<c>- type: DataPort</c>) connecting a machine's PCB net to a shared <see cref="Channel"/>
/// across the same space/grid via <see cref="Asswipe.Shared.Systems.Machines.DataWireSystem"/>.
/// </summary>
[NotReplicated]
public struct DataPortComponent : IComponent
{
    public string Channel = "bus_0";
    public string Net = "data";
    public DataPortMode Mode = DataPortMode.Bidirectional;
    public bool RequirePower = true;
    public string PowerNet = "power";

    public DataPortComponent() { }
}
