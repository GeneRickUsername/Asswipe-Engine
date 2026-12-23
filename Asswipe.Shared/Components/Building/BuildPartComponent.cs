using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Building;

/// <summary>On an item: which step of its tree it is at (<c>- type: BuildPart</c>). Steps name it by this.</summary>
[NotReplicated]
public struct BuildPartComponent : IComponent
{
    public string Id = string.Empty;

    public BuildPartComponent() { }
}
