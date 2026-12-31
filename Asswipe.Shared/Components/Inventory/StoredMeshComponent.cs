using Asswipe.Shared.Components.Mesh;

namespace Asswipe.Shared.Components.Inventory;

[Asswipe.Shared.Network.NotReplicated]
public struct StoredMeshComponent : IComponent
{
    public bool HasMesh;
    public RenderMeshComponent Mesh;
    public bool HasLoad;
    public LoadMeshComponent Load;
}
