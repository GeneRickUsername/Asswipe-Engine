using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

public sealed class WeaponSocketDefinition
{
    /// <summary>Bone of the weapon's skeletal mesh the socket is attached to (empty: the weapon's root).</summary>
    public string Bone = string.Empty;
    public string Name = "Socket";
    public WeaponSocketKind Kind = WeaponSocketKind.Custom;
    /// <summary>In the weapon's frame (m).</summary>
    public Vector3 Position;
    /// <summary>In the weapon's frame. Quaternion [x, y, z, w] or Euler degrees [pitch, yaw, roll].</summary>
    public Quaternion Rotation = Quaternion.Identity;
}

