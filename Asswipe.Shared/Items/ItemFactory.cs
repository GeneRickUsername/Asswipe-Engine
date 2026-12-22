using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Items;

/// <summary>Making the items of a kit: a kit names either a weapon or an entity.</summary>
public static class ItemFactory
{
    /// <summary>Quiver and stack size when the weapon names no count.</summary>
    public const int DefaultBowAmmo = 20, DefaultAmmo = 1;

    public static int StartingAmmo(CombatWeaponPrototype? w) =>
        w == null ? 0 : w.Kind == WeaponKind.Firearm ? w.MagazineSize : w.Count > 0 ? w.Count : w.Kind == WeaponKind.Bow ? DefaultBowAmmo : DefaultAmmo;

    /// <summary>The weapon a kit entry stands for (by its own id, or an entity with a <c>WeaponItem</c>), or null.</summary>
    public static CombatWeaponPrototype? WeaponOf(PrototypeManager proto, string id)
    {
        if (proto.TryIndex<CombatWeaponPrototype>(id) is { } weapon) return weapon;
        if (proto.TryGetEntityPrototype(id) is not { } entity || !entity.Components.TryGetValue("WeaponItem", out var fields)) return null;
        return fields.TryGetValue("weapon", out var named) && named is string name ? proto.TryIndex<CombatWeaponPrototype>(name) : null;
    }

    /// <summary>The entity of a carried weapon: its <c>[weapon]Item</c> prototype, or a bare one.</summary>
    public static Entity SpawnWeapon(PrototypeManager proto, World world, CombatWeaponPrototype weapon, int count)
    {
        string id = weapon.ID + "Item";
        var item = proto.TryGetEntityPrototype(id) != null ? proto.SpawnFromPrototype(id) : world.Create();
        if (!item.Has<ItemComponent>()) item.Add(new ItemComponent());
        var data = new WeaponItemComponent { Weapon = weapon.ID, Ammo = count > 0 ? count : StartingAmmo(weapon) };
        if (item.Has<WeaponItemComponent>()) item.Set(data);
        else item.Add(data);
        return item;
    }

    /// <summary>Hands an item takes.</summary>
    public static int HandsNeeded(PrototypeManager proto, Entity item) =>
        item.Has<WeaponItemComponent>() && proto.TryIndex<CombatWeaponPrototype>(item.Get<WeaponItemComponent>().Weapon) is { TwoHanded: true } ? 2 : 1;
}
