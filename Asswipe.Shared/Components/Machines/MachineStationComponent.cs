using System.Numerics;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Machines;

/// <summary>On a character that keeps its place at a machine (MachineStationSystem).</summary>
[NotReplicated]
public struct MachineStationComponent : IComponent
{
    public Entity Machine;
    /// <summary>At its board bay, not its controls.</summary>
    public bool Board;
    /// <summary>On a server: the client says it is there. The server knows by itself only who operates the controls.</summary>
    public bool Asked;
    /// <summary>On its way back, the nearest it has got (m), and for how long (s) it has got no nearer.</summary>
    public bool Returning;
    public float Nearest, Stuck;
    /// <summary>Where it stays instead, in the machine's space, when something keeps it from its proper place.</summary>
    public Vector3? Instead;

    public MachineStationComponent() { Machine = Entity.Null; }
}
