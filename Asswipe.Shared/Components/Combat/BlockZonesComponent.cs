using System.Numerics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Areas around a character that its guard can cover (<c>- type: BlockZones</c>): high, middle, low, left, right. While
/// blocking, the zone nearest the aim is the active one: the guarding hand moves to that zone's guard pose (so the
/// weapon's block rails physically lie across it), and a hit whose path crosses a rail, or that lands inside the zone, is
/// blocked. A hit anywhere else gets through the opening. Characters without zones keep the plain guard arc.
/// </summary>
public struct BlockZonesComponent : IComponent
{
    public List<BlockZone> Zones;

    /// <summary>Zone the guard covers this frame (-1 = not guarding).</summary>
    [YamlIgnore] public int Active;

    /// <summary>Zone to guard regardless of the aim (AI, scripted guards, tests); -1 = follow the aim.</summary>
    [YamlIgnore] public int Forced;

    public BlockZonesComponent()
    {
        Zones = new List<BlockZone>();
        Active = -1;
        Forced = -1;
    }
}


