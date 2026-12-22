using Asswipe.Shared.Machines;
using Asswipe.Shared.Network;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Machines;

/// <summary>
/// A machine's logic board (<c>- type: Board</c>): the only way its doodads affect each other. Parts read and write
/// named nets; controls drive nets through <see cref="DoodadOutputComponent"/>. See machine-interaction/DESIGN.md
/// sections 18 and 21. Evaluated where the machine is authoritative (the server, or an offline client).
/// </summary>
[NotReplicated]
public struct BoardComponent : IComponent
{
    public List<BoardPart> Parts;

    /// <summary>Net levels and part memory, made on the first tick.</summary>
    [YamlIgnore] public LogicBoard? Logic { get; set; }

    /// <summary>Nets being driven by a pulser, with the time left (s).</summary>
    [YamlIgnore] public Dictionary<string, float>? Probes { get; set; }
}
