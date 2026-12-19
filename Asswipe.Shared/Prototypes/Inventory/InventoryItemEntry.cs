using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Inventory;

/// <summary>An item in one slot of a worn container.</summary>
public sealed class InventoryItemEntry
{
    /// <summary>Socket whose worn piece is the container.</summary>
    public string Container = string.Empty;
    /// <summary>The container's slot name.</summary>
    public string Slot = string.Empty;
    /// <summary>A weapon id (CombatWeapon) or an entity id.</summary>
    public string Item = string.Empty;
    /// <summary>Rounds / copies for a weapon (0 = the weapon's own default).</summary>
    public int Count;
}

