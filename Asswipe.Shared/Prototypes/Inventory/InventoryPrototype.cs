using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Inventory;

/// <summary>
/// A kit: what a character carries (<c>- type: inventory</c>), authored in Editor Selector > Inventory Editor on its
/// <see cref="User"/> entity and loaded by <c>- type: LoadKit</c>.
///
/// <list type="bullet">
/// <item><see cref="Armor"/>: which armor piece entity (an entity with an ArmorPiece component) is worn in which of the
/// body's armor sockets. The sockets themselves (bone, fit, scale) belong to the body: an ArmorSockets component on the
/// character prototype. Containers (belts, bandoliers) are armor pieces with a Container component.</item>
/// <item><see cref="Items"/>: what goes in each container slot: a weapon (added to the Loadout and carried at that slot)
/// or any other entity (spawned and kept at the slot).</item>
/// </list>
/// </summary>
public sealed class InventoryPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Entity prototype the kit was authored on (the editor opens it by default).</summary>
    public ProtoId<EntityPrototype> User = default;

    public List<InventoryArmorEntry> Armor = new();
    public List<InventoryItemEntry> Items = new();
}

/// <summary>An armor piece worn at a socket.</summary>
public sealed class InventoryArmorEntry
{
    public string Socket = string.Empty;
    /// <summary>Entity id of the piece (has an ArmorPiece component; containers also have a Container component).</summary>
    public string Item = string.Empty;
}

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
