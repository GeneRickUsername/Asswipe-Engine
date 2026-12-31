using System.Numerics;

namespace Asswipe.Shared.Components.Gravity;

/// <summary>Gravity toward the bottom (-Y) of a box around the entity (<c>- type: GravityBox</c>), turned as the entity is.</summary>
public struct GravityBoxComponent : IComponent
{
    /// <summary>The whole box (m).</summary>
    public Vector3 Size = new(8f, 4f, 8f);
    /// <summary>From the entity to the middle of the box, in its own axes (m).</summary>
    public Vector3 Offset;
    /// <summary>In g.</summary>
    public float Strength = 1f;

    public GravityBoxComponent() { }
}
