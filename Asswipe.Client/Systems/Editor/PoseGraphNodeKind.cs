using System.Numerics;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Editor;

public enum PoseGraphNodeKind : byte
{
    /// <summary>The guard stance: no move running.</summary>
    Stance = 0,
    /// <summary>Locked up in the clinch, no move running.</summary>
    Clinch,
    /// <summary>A move (its node shows its strike pose).</summary>
    Move,
}

