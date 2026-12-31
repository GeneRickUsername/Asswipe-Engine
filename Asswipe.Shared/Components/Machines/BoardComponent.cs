using Asswipe.Shared.Machines;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// A logic board (<c>- type: Board</c>), on the machine it is in or on the item it is while out of one (see
/// <see cref="BoardBayComponent"/>): the only way a machine's doodads affect each other. Parts read and write
/// named nets; controls drive nets through <see cref="DoodadOutputComponent"/>. See machine-interaction/DESIGN.md
/// sections 18 and 21. Evaluated where the machine is authoritative (the server, or an offline client); a client of a
/// server only gets what is on it, to show and work on.
/// </summary>
public struct BoardComponent : IComponent
{
    public List<BoardPart> Parts;
    /// <summary>
    /// Once a board has been worked on by hand, its wiring: joined wires make one node. Null = wired by the net names
    /// on the parts.
    /// </summary>
    public List<BoardWire>? Wires;

    /// <summary>Net levels and part memory, made on the first tick.</summary>
    [YamlIgnore] public LogicBoard? Logic { get; set; }

    /// <summary>Nets being driven by a pulser, with the time left (s).</summary>
    [YamlIgnore] public Dictionary<string, float>? Probes { get; set; }
}
