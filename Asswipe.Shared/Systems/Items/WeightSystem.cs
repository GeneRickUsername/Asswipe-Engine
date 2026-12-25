using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Systems.Items;

/// <summary>What items weigh, and how much someone has on them.</summary>
public sealed class WeightSystem : EntitySystem
{
    private WeightRulesPrototype? _rules;

    public WeightRulesPrototype Rules => _rules ??= Proto.TryIndex<WeightRulesPrototype>(WeightRulesPrototype.DefaultId) ?? new WeightRulesPrototype();

    /// <summary>What one item weighs without what is in it (kg). Weapons say it, armor is as heavy as its panels, and for the rest it goes by size.</summary>
    public float Of(Entity item)
    {
        if (item.Has<WeaponItemComponent>() && ItemFactory.WeaponOf(Proto, item.Get<WeaponItemComponent>().Weapon) is { } weapon) return weapon.MassKg;
        if (item.Has<ArmorPieceComponent>() && item.Get<ArmorPieceComponent>().Panels is { Count: > 0 } panels)
            return panels.Sum(p => ArmorPieceAuthoring.PanelMassKg(p, id => Proto.TryIndex<LayerMaterialPrototype>(id)));
        if (item.Has<LooseBodyComponent>()) return item.Get<LooseBodyComponent>().Mass;
        return Rules.Of(ItemPlacements.Size(item).Size);
    }

    /// <summary>All that someone wears, holds and carries, with what is in their bags (kg).</summary>
    public float Carried(Entity body)
    {
        var found = new HashSet<Entity>();
        var open = new Stack<Entity>([body]);
        while (open.TryPop(out var holder))
            foreach (var item in In(holder))
                if (item != body && SkeletonHierarchy.IsAlive(item) && found.Add(item)) open.Push(item);
        return found.Sum(Of);
    }

    /// <summary>What is directly in or on something. With a server the items say where they are, and offline what holds them does.</summary>
    private IEnumerable<Entity> In(Entity holder)
    {
        IEnumerable<Entity> found = ItemPlacements.In(Core.World, holder);
        if (holder.Has<WornArmorComponent>()) found = found.Concat(holder.Get<WornArmorComponent>().Pieces ?? []);
        if (holder.Has<HandsComponent>())
            found = found.Concat((holder.Get<HandsComponent>().Hands ?? []).Where(h => SkeletonHierarchy.IsAlive(h) && h.Has<HandComponent>()).Select(h => h.Get<HandComponent>().Held));
        if (holder.Has<HolsterComponent>()) found = found.Concat((holder.Get<HolsterComponent>().Slots ?? []).Select(s => s.Storage.Item));
        if (holder.Has<ContainerComponent>()) found = found.Concat((holder.Get<ContainerComponent>().Slots ?? []).Select(s => s.Item));
        if (holder.Has<InventoryGridComponent>()) found = found.Concat((holder.Get<InventoryGridComponent>().Entries ?? []).Select(e => e.Item));
        return found.ToList();
    }
}
