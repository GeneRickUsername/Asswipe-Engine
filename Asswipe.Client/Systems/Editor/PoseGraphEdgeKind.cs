using System.Numerics;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Editor;

public enum PoseGraphEdgeKind : byte
{
    /// <summary>Stance (or clinch) into a move: its windup and strike.</summary>
    Start = 0,
    /// <summary>A move's "next" link: the first part of its recovery, then the next move's windup and strike.</summary>
    Link,
    /// <summary>A move back to the stance (or the clinch): its whole recovery.</summary>
    Return,
    /// <summary>Stance into the clinch (the engage time).</summary>
    Engage,
    /// <summary>Pose graph: a windup carrying on by itself into the strike it loads.</summary>
    Carry,
}

