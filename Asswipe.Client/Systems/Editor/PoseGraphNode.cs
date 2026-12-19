using System.Numerics;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Editor;

public sealed class PoseGraphNode
{
    public int Index;
    public string Name = string.Empty;
    public PoseGraphNodeKind Kind;
    public AttackDefinition? Move;
    /// <summary>Column (tier) and row of the layout, and the node's spot on the plane (metres, x right, z toward the camera).</summary>
    public int Column, Row;
    public Vector2 Position;
    public bool InClinch;
    /// <summary>Where the node's move goes when no press links it on (the stance, or the clinch for clinch moves).</summary>
    public int ReturnTo;
}

