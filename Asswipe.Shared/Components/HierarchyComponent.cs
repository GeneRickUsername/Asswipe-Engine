using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components;

public struct HierarchyComponent : IComponent
{
    public int ParentEntityId; // Set to -1 or null if root
    public List<int> ChildrenIds;

    public HierarchyComponent(int parentId = -1)
    {
        ParentEntityId = parentId;
        ChildrenIds = new List<int>();
    }
}
