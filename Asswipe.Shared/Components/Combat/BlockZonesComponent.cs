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

public sealed class BlockZone
{
    public string Name = "Mid";
    /// <summary>Box centre in the rig's frame (m): +X left, +Y up, +Z forward.</summary>
    public Vector3 Center;
    public Vector3 HalfExtents = new(0.3f, 0.25f, 0.3f);
    /// <summary>Where the guarding hand's grip goes to cover the zone (rig frame).</summary>
    public Vector3 GuardHand;
    /// <summary>Direction the held weapon points (its +Z) while guarding here, rig frame: lay the blade across the zone.</summary>
    public Vector3 GuardForward = Vector3.UnitY;
    /// <summary>The weapon's +Y while guarding here (rig frame): which way the edge faces.</summary>
    public Vector3 GuardUp = Vector3.UnitZ;

    public bool Contains(Vector3 rigLocal, float margin = 0f)
    {
        Vector3 d = Vector3.Abs(rigLocal - Center);
        return d.X <= HalfExtents.X + margin && d.Y <= HalfExtents.Y + margin && d.Z <= HalfExtents.Z + margin;
    }
}
