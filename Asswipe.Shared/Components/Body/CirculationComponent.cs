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
    /// <summary>Bleeding (litres/s) per point of penetrating / blunt body damage.</summary>
    public float BleedPerDamage;
    public float BluntBleedPerDamage;
    /// <summary>Seconds for bleeding to clot down to a third.</summary>
    public float ClotTime;
    /// <summary>Blood fraction below which oxygen starts to fall, and at which the character dies.</summary>
    public float FaintBlood;
    public float DeathBlood;
    /// <summary>Seconds with almost no oxygen (heart stopped) before death.</summary>
    public float HypoxiaDeath;

    [YamlIgnore] public float Blood;
    [YamlIgnore] public float Bleeding;
    [YamlIgnore] public float Oxygen;
    [YamlIgnore] public float HeartRate;
    [YamlIgnore] public float Hypoxia;
    [YamlIgnore] public bool Initialized;

    public readonly float BloodFraction => MaxBlood <= 0f ? 1f : Math.Clamp(Blood / MaxBlood, 0f, 1f);

    public CirculationComponent()
    {
        MaxBlood = 5f;
        BleedPerDamage = 0.0035f;
        BluntBleedPerDamage = 0.0006f;
        ClotTime = 25f;
        FaintBlood = 0.72f;
        DeathBlood = 0.45f;
        HypoxiaDeath = 20f;
        Blood = 5f;
        Bleeding = 0f;
        Oxygen = 1f;
        HeartRate = 70f;
        Hypoxia = 0f;
        Initialized = false;
    }
}
