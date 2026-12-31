namespace Asswipe.Shared.Components.Mesh;

/// <summary>
/// Identifier to load a non-dynamic mesh from.
/// </summary>
public struct LoadMeshComponent : IComponent
{
    public string MeshPath;
    /// <summary>Moves the model (m, before the entity's scale), when its origin isn't where the entity's should be.</summary>
    public System.Numerics.Vector3 Offset;
}
