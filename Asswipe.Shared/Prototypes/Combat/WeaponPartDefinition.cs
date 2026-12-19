using System.Numerics;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Combat;

public sealed class WeaponPartDefinition
{
    /// <summary>Bone of the weapon's skeletal mesh the part follows (empty: driven by its role).</summary>
    public string Bone = string.Empty;
    public string Name = "Part";
    public WeaponPartRole Role = WeaponPartRole.Frame;
    /// <summary>Box centre in the weapon's frame (m).</summary>
    public Vector3 Position;
    public Quaternion Rotation = Quaternion.Identity;
    /// <summary>Full box size (m).</summary>
    public Vector3 Size = new(0.03f, 0.03f, 0.1f);
    public Vector4 Color = new(0.15f, 0.15f, 0.16f, 1f);
}

