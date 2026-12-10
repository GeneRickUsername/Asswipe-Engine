using System.Numerics;
using Asswipe.Shared.Combat;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// Blood and oxygen (<c>- type: Circulation</c>). CirculationSystem bleeds the character from its wounds, pumps with the
/// heart's function, and works out blood oxygen from the pump, the lungs and the blood left. Low oxygen fades
/// consciousness (NerveSystem); too little blood, or too long without oxygen, kills.
/// </summary>
public struct CirculationComponent : IComponent
{
    /// <summary>Litres.</summary>
    public float MaxBlood;
    /// <summary>Bleeding (litres/s) per point of body damage from an open wound, before its kind's scale.</summary>
    public float BleedPerDamage;
    /// <summary>A piercing wound (a hole) bleeds this much of <see cref="BleedPerDamage"/>: a little.</summary>
    public float PierceBleedScale;
    /// <summary>A slashing wound (a cut along the swing) bleeds this much of <see cref="BleedPerDamage"/>: a lot.</summary>
    public float SlashBleedScale;
    /// <summary>A crushing wound (a bruise) bleeds this little on the outside (litres/s per point of damage)...</summary>
    public float BluntBleedPerDamage;
    /// <summary>...and this much inside (litres/s per point of damage): it pools in the tissue, it does not drip.</summary>
    public float BruiseInternalBleedPerDamage;
    /// <summary>Seconds for a small bleed to clot down to a third. Heavier bleeds clot slower (<see cref="ClotCapacity"/>).</summary>
    public float ClotTime;
    /// <summary>
    /// Bleed rate (litres/s) at which clotting is half as fast as for a trickle: a wound's clotting rate is
    /// (1.1 / <see cref="ClotTime"/>) / (1 + rate / ClotCapacity). Small cuts close quickly, a big gash keeps going.
    /// </summary>
    public float ClotCapacity;
    /// <summary>Blood fraction at which clotting has slowed to half (the clotting factors are bleeding out too).</summary>
    public float ClotFactorBlood;
    /// <summary>
    /// An open wound of at least this much damage (or bleeding at least <see cref="ArterialRate"/> litres/s) has opened an
    /// artery: it spurts with every heartbeat and clots much slower.
    /// </summary>
    public float ArterialDamage;
    public float ArterialRate;
    /// <summary>An arterial bleed's clotting rate is the usual one times this.</summary>
    public float ArterialClotScale;
    /// <summary>Blood fraction below which oxygen starts to fall, and at which the character dies.</summary>
    public float FaintBlood;
    public float DeathBlood;
    /// <summary>Seconds with almost no oxygen (heart stopped) before death.</summary>
    public float HypoxiaDeath;

    [YamlIgnore] public float Blood;
    /// <summary>Total bleeding (litres/s), outside and inside, as of the last update.</summary>
    [YamlIgnore] public float Bleeding;
    /// <summary>Bleeding into the tissue (bruises, organs hit by blunt force): drains blood, drips nothing.</summary>
    [YamlIgnore] public float InternalBleeding;
    /// <summary>Open bleeds, each clotting at its own rate (most <see cref="MaxBleeds"/>; the smallest merge into the next).</summary>
    [YamlIgnore] public List<Bleed>? Bleeds;
    [YamlIgnore] public int NextBleedId;
    /// <summary>Where the heart is in its beat (cycles, 0..1): arterial bleeds spurt on the beat.</summary>
    [YamlIgnore] public float PulsePhase;
    /// <summary>Blood pressure now relative to a resting full body (0 = none): the heart's pump and the blood left.</summary>
    [YamlIgnore] public float Pressure;
    [YamlIgnore] public float Oxygen;
    [YamlIgnore] public float HeartRate;
    [YamlIgnore] public float Hypoxia;
    [YamlIgnore] public bool Initialized;

    public const int MaxBleeds = 16;

    public readonly float BloodFraction => MaxBlood <= 0f ? 1f : Math.Clamp(Blood / MaxBlood, 0f, 1f);

    public CirculationComponent()
    {
        MaxBlood = 5f;
        BleedPerDamage = 0.002f;
        PierceBleedScale = 0.5f;
        SlashBleedScale = 1.5f;
        BluntBleedPerDamage = 0.00006f;
        BruiseInternalBleedPerDamage = 0.00012f;
        ClotTime = 13f;
        ClotCapacity = 0.06f;
        ClotFactorBlood = 0.6f;
        ArterialDamage = 30f;
        ArterialRate = 0.1f;
        ArterialClotScale = 0.3f;
        FaintBlood = 0.72f;
        DeathBlood = 0.45f;
        HypoxiaDeath = 20f;
        Blood = 5f;
        Bleeding = 0f;
        InternalBleeding = 0f;
        Bleeds = null;
        NextBleedId = 0;
        Oxygen = 1f;
        HeartRate = 70f;
        Hypoxia = 0f;
        Initialized = false;
    }
}

/// <summary>
/// One wound bleeding out of the body (<see cref="CirculationComponent.Bleeds"/>). Where it is lives with WoundBleedSystem,
/// which drips <see cref="LostLastStep"/> from it.
/// </summary>
public sealed class Bleed
{
    public int Id;
    public WoundKind Kind;
    /// <summary>Litres/s now.</summary>
    public float Rate;
    /// <summary>Litres it lost in the last circulation step.</summary>
    public float LostLastStep;
    /// <summary>Hit details for whoever shows the wound: the bone, the point (world) and the blow's direction.</summary>
    public string Bone = string.Empty;
    public Silk.NET.Maths.Vector3D<double> Point;
    public Vector3 Direction;
    /// <summary>Which way the cut runs along the skin (slashing; world, unit), zero when unknown.</summary>
    public Vector3 CutAxis;
    public float CutLength;
    /// <summary>An artery is open: it spurts with the heartbeat (WoundBleedSystem shows it as a jet).</summary>
    public bool Arterial;
}
