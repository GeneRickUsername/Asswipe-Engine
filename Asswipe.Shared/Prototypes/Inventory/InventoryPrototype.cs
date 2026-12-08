using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Inventory;

/// <summary>
/// What a character carries (<c>- type: inventory</c>), authored in Editor Selector > Inventory Editor on its
/// <see cref="User"/> entity and loaded by <c>- type: LoadInventory</c>.
///
/// <list type="bullet">
/// <item><see cref="Sockets"/>: named armor sockets on the user's skeleton, each a bone and a fit (offset and rotation in
/// the bone's frame). A piece worn at a socket sits exactly there.</item>
/// <item><see cref="Armor"/>: which armor piece entity (an entity with an ArmorPiece component) is worn at which socket.
/// Containers (belts, bandoliers) are armor pieces with a Container component.</item>
/// <item><see cref="Items"/>: what goes in each container slot: a weapon (added to the Loadout and carried at that slot)
/// or any other entity (spawned and kept at the slot).</item>
/// </list>
/// </summary>
public sealed class InventoryPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    /// <summary>Entity prototype the inventory was authored on (the editor opens it by default).</summary>
    public ProtoId<EntityPrototype> User = default;

    public List<InventorySocket> Sockets = new();
    public List<InventoryArmorEntry> Armor = new();
    public List<InventoryItemEntry> Items = new();

    public InventorySocket? Socket(string name) => Sockets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
}

/// <summary>An armor socket on the user's skeleton.</summary>
public sealed class InventorySocket
{
    public string Name = "Socket";
    public string Bone = "chest";
    /// <summary>Offset from the bone, in the bone's frame (m).</summary>
    public Vector3 Offset;
    /// <summary>Piece frame relative to the bone's frame.</summary>
    public Quaternion Rotation = Quaternion.Identity;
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
