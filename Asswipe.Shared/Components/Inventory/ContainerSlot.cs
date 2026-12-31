using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Tools;
using Asswipe.Shared.Items;
using Asswipe.Shared.Prototypes.Combat;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Inventory;

/// <summary>One item slot of a <see cref="ContainerComponent"/>.</summary>
public sealed class ContainerSlot
{
    public string Name = "Slot";

    /// <summary>The item entity stored in the slot now (set when a kit or populate fills it), or Entity.Null.</summary>
    [YamlIgnore] public Entity Item = Entity.Null;

    /// <summary>Socket position in the container's frame (m).</summary>
    public Vector3 Position;

    /// <summary>Orientation of the stored item's own frame (a weapon's +Z = blade / barrel) in the container's frame.</summary>
    public Quaternion Rotation = Quaternion.Identity;

    /// <summary>
    /// What the slot takes: weapon kinds (Blade, Firearm, Throwable...), entity or weapon ids, "Tool" for
    /// anything that works as a tool, or "Item" for any non-weapon. Empty = anything.
    /// </summary>
    public List<string> Accepts = new();

    /// <summary>Two-handed weapons fit only when this is false.</summary>
    public bool OneHandedOnly = true;

    /// <summary>The biggest item that fits.</summary>
    public ItemSize MaxSize = ItemSize.Huge;

    /// <summary>Hand that draws a weapon from this slot.</summary>
    public string Hand = "hand.R";

    /// <summary>True when the slot takes <paramref name="itemId"/>; <paramref name="weapon"/> is its weapon, if it is one.</summary>
    public bool Takes(string itemId, CombatWeaponPrototype? weapon, bool tool = false)
    {
        if (weapon != null && OneHandedOnly && weapon.TwoHanded) return false;
        if (Accepts.Count == 0) return true;
        foreach (var a in Accepts)
        {
            if (tool && string.Equals(a, "Tool", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(a, itemId, StringComparison.OrdinalIgnoreCase)) return true;
            if (weapon != null && string.Equals(a, weapon.Kind.ToString(), StringComparison.OrdinalIgnoreCase)) return true;
            if (weapon == null && string.Equals(a, "Item", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>True when the slot takes this very item, whatever is in it now.</summary>
    public bool Takes(Entity item, CombatWeaponPrototype? weapon) =>
        ItemPlacements.Size(item).Size <= MaxSize &&
        Takes(weapon?.ID ?? "Item", weapon, item.Has<ToolComponent>() || item.Has<BoardToolComponent>());

    public Quaternion SafeRotation => Rotation.LengthSquared() > 1e-8f ? Quaternion.Normalize(Rotation) : Quaternion.Identity;
}

