using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Building;

/// <summary>On an item: which step of its tree it is at (<c>- type: BuildPart</c>). Steps name it by this.</summary>
[NotReplicated]
public struct BuildPartComponent : IComponent
{
    public string Id = string.Empty;
    /// <summary>The qualities of all steps that went into it added up, and how many those were.</summary>
    public int Quality, Steps;

    public BuildPartComponent() { }
}
