using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Economy;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Data.Economy;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Prototypes.Economy;
using Asswipe.Shared.Systems.Economy;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// What pressing a <see cref="CoinHolderComponent"/> does. Coins in hand go into the <see cref="CashBoxComponent"/> behind it.
/// With none, an unlocked box opens or shuts, and a locked one hands out what wasn't spent. Offline only, like boards.
/// </summary>
public sealed class CashBoxSystem : EntitySystem
{
    [Dependency] private BagGridSystem _bags = default!;
    [Dependency] private CoinStackSystem _coins = default!;
    [Dependency] private WorthSystem _worth = default!;
    [Dependency] private ClientNetworkManager _network = default!;

    /// <summary>Where returned coins come out, from the holder's handle in the machine's space (m).</summary>
    private static readonly Vector3 Out = new(0f, -0.05f, 0.08f);
    private static readonly QueryDescription Boxes = new QueryDescription().WithAll<CashBoxComponent, InventoryGridComponent, MachineControlComponent>();

    /// <summary>The open cash box of the machine someone is at, or nothing.</summary>
    public static Entity OpenFor(World world, Entity who)
    {
        var found = Entity.Null;
        if (!SkeletonHierarchy.IsAlive(who) || !who.Has<MachineOperatorComponent>()) return found;
        var machine = who.Get<MachineOperatorComponent>().Machine;
        world.Query(in Boxes, (Entity e, ref CashBoxComponent box, ref InventoryGridComponent grid, ref MachineControlComponent control) =>
        {
            if (control.Machine == machine && box.Unlocked && grid.IsOpen) found = e;
        });
        return found;
    }

    [Event]
    public void OnPressed(Entity<CoinHolderComponent> holder, ref ControlPressedEvent ev)
    {
        if (_network.IsConnected || !holder.Owner.Has<MachineControlComponent>()) return;
        var machine = holder.Owner.Get<MachineControlComponent>().Machine;
        if (machine != Entity.Null && machine.IsAlive() && machine.Has<MachineComponent>()) Press(machine.Get<MachineComponent>().Operator, holder.Owner);
    }

    public void Press(Entity who, Entity holder)
    {
        if (!holder.Has<CashBoxComponent>() || !holder.Has<InventoryGridComponent>() || _worth.Money(holder.Get<CoinHolderComponent>().Money) is not { } money) return;
        Fill(holder);
        var offered = HandsSystem.All(who).Select(HandsSystem.Held).Where(item => CoinStackSystem.IsCoin(item, money.ID)).Distinct().ToList();
        if (offered.Count > 0)
        {
            foreach (var coins in offered) Insert(who, holder, coins, money);
            return;
        }
        if (holder.Get<CashBoxComponent>().Unlocked)
        {
            ref var grid = ref holder.Get<InventoryGridComponent>();
            grid.IsOpen = !grid.IsOpen;
            return;
        }
        long owed = MoneyMath.Units(money, holder.Get<CoinHolderComponent>().Credit);
        holder.Get<CoinHolderComponent>().Credit = MoneyMath.Amount(money, owed - PayOut(holder, money, owed));
    }

    /// <summary>The coins it has at first are only made when someone uses it.</summary>
    private void Fill(Entity holder)
    {
        if (holder.Get<CashBoxComponent>().Filled) return;
        holder.Get<CashBoxComponent>().Filled = true;
        foreach (var (kind, count) in holder.Get<CashBoxComponent>().Float)
        {
            var coins = _coins.Make(kind, count);
            if (coins != Entity.Null) Put(holder, coins);
        }
    }

    private void Put(Entity holder, Entity item)
    {
        var size = item.Has<ItemComponent>() ? item.Get<ItemComponent>() : new ItemComponent();
        ref var grid = ref holder.Get<InventoryGridComponent>();
        for (int i = 0; i < grid.Width * grid.Height; i++)
            if (grid.Insert(item, i % grid.Width, i / grid.Width, size.CellsWide, size.CellsHigh)) { _bags.Hide(item); return; }
        DespawnEntity(item);
    }

    /// <summary>As many of the coins as fit go in: onto stacks of the same first, and the rest as they are.</summary>
    private void Insert(Entity who, Entity holder, Entity coins, MoneyPrototype money)
    {
        long worth = MoneyMath.Units(money, coins.Get<WorthComponent>().Amount);
        int count = coins.Get<CoinComponent>().Count, went = 0;
        foreach (var stack in Stacks(holder, money))
            if (went < count) went += _coins.Merge(who, coins, stack);
        if (went < count && _bags.Store(who, holder, coins)) went = count;
        ref var credit = ref holder.Get<CoinHolderComponent>();
        credit.Credit = MoneyMath.Amount(money, MoneyMath.Units(money, credit.Credit) + went * worth);
    }

    private static List<Entity> Stacks(Entity holder, MoneyPrototype money) =>
        holder.Get<InventoryGridComponent>().Entries?.Select(e => e.Item).Where(item => CoinStackSystem.IsCoin(item, money.ID)).ToList() ?? [];

    /// <summary>Hands out coins, as near to what is owed as the ones in the box go. Returns how much.</summary>
    private long PayOut(Entity holder, MoneyPrototype money, long owed)
    {
        var stacks = Stacks(holder, money);
        var kinds = stacks.Select(s => (Worth: MoneyMath.Units(money, s.Get<WorthComponent>().Amount), s.Get<CoinComponent>().Count)).ToList();
        var give = MoneyMath.Change(kinds, owed);
        var control = holder.Get<MachineControlComponent>();
        var at = MachineControlGeometry.ToWorld(control.Machine.Get<TransformComponent>(), control.Handle + Out);
        long paid = 0;
        for (int i = 0; i < stacks.Count; i++)
        {
            if (give[i] == 0) continue;
            var coins = give[i] == kinds[i].Count ? stacks[i] : _coins.Split(stacks[i], give[i]);
            if (coins == Entity.Null) continue;
            if (coins == stacks[i])
            {
                holder.Get<InventoryGridComponent>().Remove(coins);
                _bags.Show(coins);
            }
            _coins.Drop(coins, at);
            paid += give[i] * kinds[i].Worth;
        }
        return paid;
    }
}
