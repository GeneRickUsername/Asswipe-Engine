using Asswipe.Shared.Data.Body;

namespace Asswipe.Shared.Components.Skills;

/// <summary>What a medic has specialized in (<c>- type: Medic</c>): points by branch.</summary>
public struct MedicComponent : IComponent
{
    public Dictionary<MedicBranch, int> Points = new();

    public MedicComponent() { }

    public readonly int In(MedicBranch branch) => Points != null && Points.TryGetValue(branch, out int points) ? points : 0;
}
