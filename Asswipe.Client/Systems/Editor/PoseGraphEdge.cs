using System.Numerics;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Editor;

public sealed class PoseGraphEdge
{
    public int Index;
    public int From, To;
    public PoseGraphEdgeKind Kind;
    /// <summary>Seconds from the "from" node's pose to the "to" node's pose (authored, agility 1001).</summary>
    public float Time;
    /// <summary>How <see cref="Time"/> is made up, for the info panel.</summary>
    public string Breakdown = string.Empty;
}

