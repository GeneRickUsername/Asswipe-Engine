using Asswipe.Shared.Data.Building;

namespace Asswipe.Shared.Components.Skills;

/// <summary>What a builder has specialized in (<c>- type: Builder</c>): points by branch.</summary>
public struct BuilderComponent : IComponent
{
    public Dictionary<BuildBranch, int> Points = new();

    public BuilderComponent() { }

    public readonly int In(BuildBranch branch) => Points != null && Points.TryGetValue(branch, out int points) ? points : 0;
}
