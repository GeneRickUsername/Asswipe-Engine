using Asswipe.Shared.Components.Movement;
using System.Numerics;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Maps;

/// <summary>A static box: <see cref="Size"/> is the full size in its own (rotated) frame, centred on <see cref="Position"/>.</summary>
public sealed class MapBrush
{
    [YamlMember(Alias = "id")] public string Id { get; set; } = string.Empty;
    [YamlMember(Alias = "tag")] public BrushTag Tag { get; set; } = BrushTag.Floor;
    [YamlMember(Alias = "position")] public Vector3 Position { get; set; }
    /// <summary>Euler degrees [pitch, yaw, roll] (same convention as Transform.rotation).</summary>
    [YamlMember(Alias = "rotation")] public Vector3 Rotation { get; set; }
    [YamlMember(Alias = "size")] public Vector3 Size { get; set; } = new(4f, 0.5f, 4f);
    [YamlMember(Alias = "color")] public Vector4 Color { get; set; } = new(0.55f, 0.55f, 0.58f, 1f);
    [YamlMember(Alias = "collide")] public bool Collide { get; set; } = true;
    [YamlMember(Alias = "visible")] public bool Visible { get; set; } = true;

    public Quaternion Orientation => MapMath.Euler(Rotation);
}

