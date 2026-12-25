using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Audio;

namespace Asswipe.Client.Systems.Audio;

/// <summary>Holds how impacts sound (<see cref="ImpactRulesPrototype"/>) for the systems that find and play them.</summary>
public sealed class ImpactRulesSystem : EntitySystem
{
    private ImpactRulesPrototype? _rules;
    /// <summary>The default rules, or the built-in numbers (and no ship sounds) when the file is missing.</summary>
    public ImpactRulesPrototype Rules => _rules ??= Proto.TryIndex<ImpactRulesPrototype>(ImpactRulesPrototype.DefaultId) ?? new ImpactRulesPrototype();
}
