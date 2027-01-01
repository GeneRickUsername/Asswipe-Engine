using System.Numerics;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Maps;

/// <summary>
/// One auto-pickable building entry in a settlement's modular building kit (<c>- type: settlementBuilding</c>).
/// Tags footprint dimensions, allowed settlement styles, density band, slope tolerance, and corner preference.
/// </summary>
public sealed class SettlementBuildingPrototype : IPrototype
{
    [YamlMember(Alias = "id")] public string ID { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    /// <summary>Archetype name matching <c>BuildingArchetype</c> (CottageSmall, CottageLong, TownhouseNarrow, ShopCorner, Warehouse, CityMidrise).</summary>
    public string Archetype { get; set; } = "CottageSmall";
    /// <summary>Trim sheet style: <c>ArchVillage</c> (plaster/timber/clay) or <c>ArchTown</c> (brick/stone/slate).</summary>
    public string TrimStyle { get; set; } = "ArchVillage";
    /// <summary>Footprint size [width along street, depth back from street] in meters.</summary>
    public Vector2 Footprint { get; set; } = new(6f, 5f);
    public float Height { get; set; } = 5.4f;
    public List<SettlementStyle> Styles { get; set; } = new() { SettlementStyle.Village };
    public float MinDensity { get; set; } = 0f;
    public float MaxDensity { get; set; } = 1f;
    public float MaxSlopeDeg { get; set; } = 26f;
    public bool CornerPreferred { get; set; }
    public float Weight { get; set; } = 1f;
}
