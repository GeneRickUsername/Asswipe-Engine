using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Skills;

/// <summary>A fighter's talents (<c>- type: Talents</c>): a level per named talent. A talent modifies behavior through events,
/// for example poison resist 3 gives +3 when resisting poison.</summary>
public struct TalentsComponent : IComponent
{
    public Dictionary<string, int> Talents { get; set; } = new();
    public TalentsComponent() { }

    /// <summary>The bonus the named talent gives (its level; 0 when the fighter does not have it).</summary>
    public readonly int BonusFor(string talent) => Talents != null && Talents.TryGetValue(talent, out var level) ? level : 0;
}

