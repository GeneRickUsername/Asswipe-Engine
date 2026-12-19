using Asswipe.Shared.Components.Movement;
using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Maps;

public sealed class MapLane
{
    [YamlMember(Alias = "id")] public string Id { get; set; } = string.Empty;
    [YamlMember(Alias = "position")] public Vector3 Position { get; set; }
    /// <summary>Degrees about +Y; the track runs along the rotated +X.</summary>
    [YamlMember(Alias = "yaw")] public float Yaw { get; set; }
    [YamlMember(Alias = "laneCount")] public int LaneCount { get; set; } = 5;
    [YamlMember(Alias = "laneWidth")] public float LaneWidth { get; set; } = 1.6f;
    /// <summary>Half length along the track (m); 0 = endless.</summary>
    [YamlMember(Alias = "halfLength")] public float HalfLength { get; set; }
    /// <summary>The -X end: Block (stop), Arena (walk off into free movement) or Auto (Arena if a zone is just past it).</summary>
    [YamlMember(Alias = "endMin")] public LaneEndMode EndMin { get; set; }
    /// <summary>The +X end, as <see cref="EndMin"/>.</summary>
    [YamlMember(Alias = "endMax")] public LaneEndMode EndMax { get; set; }
}

