using System.Numerics;

namespace Asswipe.Client.Components.Graphics;

/// <summary>
/// Tag placed on single light probe entities to mark which cascade level and grid position they belong to.
/// </summary>
public struct CascadeProbeTagComponent : IComponent
{
    public int CascadeIndex;
    public Vector3 GridIndex; // (x, y, z) inside the cascade volume grid
}
