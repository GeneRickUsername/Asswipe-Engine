using System.Numerics;
using Asswipe.Shared.Maps;

namespace Asswipe.Shared.Components.Maps;

/// <summary>
/// A static map box (<c>geometry:</c> entry) centred on the entity's Transform. The client builds a coloured cube mesh
/// and a Bepu static for it (MapBrushSystem); the server ray-casts it analytically (MapCollision).
/// </summary>
public struct MapBrushComponent : IComponent
{
    public Vector3 Size;
    public Vector4 Color;
    public bool Collide;
    public bool Visible;
    public BrushTag Tag;

    public MapBrushComponent() { Size = Vector3.One; Color = Vector4.One; Collide = true; Visible = true; Tag = BrushTag.Floor; }
}

