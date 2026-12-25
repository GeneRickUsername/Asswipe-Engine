using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Data.Economy;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Prototypes.Economy;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>Spends the money in a machine's <see cref="CoinHolderComponent"/>s when its board asks for it. The coins stay in the cash box.</summary>
public sealed class CoinHolderSystem : EntitySystem
{
    private static readonly QueryDescription Holders = new QueryDescription().WithAll<CoinHolderComponent, MachineControlComponent>();

    /// <summary>What a chip asks for is on the wire for a single board step, so this can't wait for the frame's end.</summary>
    [Event]
    public void OnPin(Entity<MachineComponent> machine, ref PinChangedEvent ev)
    {
        var owner = machine.Owner;
        if (!owner.Has<BoardComponent>()) return;
        var logic = owner.Get<BoardComponent>().Logic;
        Core.World.Query(in Holders, (ref CoinHolderComponent holder, ref MachineControlComponent control) =>
        {
            if (control.Machine != owner) return;
            float asked = holder.On(holder.Take) is { Length: > 0 } net ? logic?.Level(net) ?? 0f : 0f;
            if (asked != holder.Asked && asked > 0f && holder.Money.Id is { } id && Proto.TryIndex<MoneyPrototype>(id) is { } money)
                holder.Credit = MoneyMath.Amount(money, Math.Max(0, MoneyMath.Units(money, holder.Credit) - MoneyMath.Units(money, asked)));
            holder.Asked = asked;
        });
    }
}
