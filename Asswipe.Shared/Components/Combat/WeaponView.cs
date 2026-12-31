using Arch.Core.Extensions;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Components.Combat;

// Transient indices for cycling and rendering. Only hands and physical sockets own items.
public readonly struct WeaponView(Entity owner)
{
    private Entity[] Hands => owner.Has<HandsComponent>() ? owner.Get<HandsComponent>().Hands ?? [] : [];
    private static bool Weapon(Entity item) => SkeletonHierarchy.IsAlive(item) && item.Has<WeaponItemComponent>();
    private static Entity InHand(Entity hand)
    {
        if (!SkeletonHierarchy.IsAlive(hand) || !hand.Has<HandComponent>()) return Entity.Null;
        var item = hand.Get<HandComponent>().Held;
        return Weapon(item) && !item.Get<WeaponItemComponent>().Thrown ? item : Entity.Null;
    }

    public Entity Held
    {
        get
        {
            var hands = Hands;
            if (owner.Has<ActiveHandComponent>())
            {
                var active = owner.Get<ActiveHandComponent>().Hand;
                if (hands.Contains(active) && !owner.Has<WeaponPreviewComponent>()) return InHand(active);
            }
            foreach (var hand in hands)
                if (InHand(hand) is var item && item != Entity.Null) return item;
            return owner.Has<WeaponPreviewComponent>() ? owner.Get<WeaponPreviewComponent>().Item : Entity.Null;
        }
    }

    private Entity Find(int index, Entity match, out int count)
    {
        count = 0;
        if (owner.Has<HolsterComponent>())
            foreach (var slot in owner.Get<HolsterComponent>().Slots)
            {
                var item = slot.Storage.Item;
                if (!Weapon(item)) continue;
                if (count == index || match == item) return item;
                count++;
            }
        foreach (var hand in Hands)
        {
            var item = InHand(hand);
            if (item == Entity.Null || !SkeletonHierarchy.TryGetParent(item, out var parent) || hand != parent) continue;
            if (count == index || match == item) return item;
            count++;
        }
        if (owner.Has<WeaponPreviewComponent>())
        {
            var preview = owner.Get<WeaponPreviewComponent>().Item;
            if (Weapon(preview))
            {
                if (count == index || match == preview) return preview;
                count++;
            }
        }
        return Entity.Null;
    }

    public int Count { get { Find(-1, Entity.Null, out int count); return count; } }
    public int Current => IndexOf(Held);
    public int IndexOf(Entity item) => item != Entity.Null && Find(-1, item, out int i) != Entity.Null ? i : -1;
    public Entity? ItemAt(int i) => i >= 0 && Find(i, Entity.Null, out _) is var it && it != Entity.Null ? it : null;
    public string? IdAt(int i) => ItemAt(i) is { } item ? item.Get<WeaponItemComponent>().Weapon : null;
    public int AmmoAt(int i) => ItemAt(i) is { } item ? item.Get<WeaponItemComponent>().Ammo : 0;
    public bool ThrownAt(int i) => ItemAt(i) is { } item && item.Get<WeaponItemComponent>().Thrown;
    public void SetAmmo(int i, int n) { if (ItemAt(i) is { } item) item.Get<WeaponItemComponent>().Ammo = n; }
    public int IndexOf(string id)
    {
        for (int i = 0; i < Count; i++) if (IdAt(i) == id) return i;
        return -1;
    }
    public IEnumerable<string?> Ids() { for (int i = 0; i < Count; i++) yield return IdAt(i); }
}

public struct WeaponPreviewComponent : IComponent
{
    public Entity Item;
}
