using System.Numerics;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Craft;

/// <summary>
/// Where other parts snap onto this one in the Factory Floor (<c>- type: AttachNodes</c>). A part without it gets one node
/// in the middle of each side, moved onto its model.
/// </summary>
[NotReplicated]
public struct AttachNodesComponent : IComponent
{
    public List<AttachNode> Nodes = new();

    public AttachNodesComponent() { }
}

public sealed class AttachNode
{
    public string Name { get; set; } = "node";
    /// <summary>In the part's own axes, as fractions of its box: (0, 0, 0) is the middle and (0, 0, 1) the middle of its +Z side.</summary>
    public Vector3 At { get; set; }
    /// <summary>Which way the node looks out of the part.</summary>
    public Vector3 Facing { get; set; } = Vector3.UnitZ;
}
