using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>Takes money out of a machine's <see cref="CoinHolderComponent"/>s when its board asks for it.</summary>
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
            int asked = holder.On(holder.Take) is { Length: > 0 } net ? (int)MathF.Round(logic?.Level(net) ?? 0f) : 0;
            if (asked != holder.Asked && asked > 0) holder.Coins = Math.Max(0, holder.Coins - asked);
            holder.Asked = asked;
        });
    }
}
