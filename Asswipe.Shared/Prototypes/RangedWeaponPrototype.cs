using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Prototypes.Weapons;

public class RangedWeaponPrototype : IPrototype
{
    [YamlMember(Alias = "id")]
    public string ID { get; set; } = string.Empty;

    public string MeshPath = string.Empty;

    public WeaponActionKind ActionKind = WeaponActionKind.ClosedBoltSemi;

    public AllowedFireModes AvailableModes = AllowedFireModes.Safe | AllowedFireModes.Semi;

    public FireSelectorMode DefaultFireMode = FireSelectorMode.Safe;

    public int BurstSize = 3;

    public bool UsesClosedBolt = true;

    public int MagazineCapacity = 30;

    public float DrawSpeed = 1.5f;

    public float MuzzleVelocity = 850.0f;

    public Vector3D<double> PrimaryGripLocalOffset;

    public Vector3D<double> ForegripOrBowHandLocalOffset;

    public Vector3D<double> AimSightLocalOffset;

    public string SlideOrBoltBoneName = string.Empty;

    public string HammerOrStringBoneName = string.Empty;

    public string MagazineOrLatchBoneName = string.Empty;

    public string SelectorBoneName = string.Empty;
}