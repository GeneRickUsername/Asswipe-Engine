using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Inventory;

/// <summary>An armor piece worn at a socket.</summary>
public sealed class InventoryArmorEntry
{
    public string Socket = string.Empty;
    /// <summary>Entity id of the piece (has an ArmorPiece component; containers also have a Container component).</summary>
    public string Item = string.Empty;
}

