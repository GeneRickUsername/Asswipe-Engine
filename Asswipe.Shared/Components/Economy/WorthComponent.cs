using Asswipe.Shared.Prototypes.Economy;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Components.Economy;

/// <summary>
/// What a thing is worth (<c>- type: Worth</c>), in whichever money it is priced in. In a stack this is one of them.
/// What has none is worth <see cref="EconomyPrototype.Unpriced"/>. Ask WorthSystem, which knows both and converts.
/// </summary>
public struct WorthComponent : IComponent
{
    public ProtoId<MoneyPrototype> Money;
    public float Amount;
}
