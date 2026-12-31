using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// Holds off pressure (<c>- type: PressureProtection</c>), on something worn or on a creature with a thick hide. The places it
/// covers can bear anything from <see cref="Least"/> to <see cref="Most"/>.
/// </summary>
public struct PressureProtectionComponent : IComponent
{
    /// <summary>Stands for every place but the nose and mouth.</summary>
    public const string Skin = "Skin";

    /// <summary>Bones, <see cref="PressureLimitsComponent.Mouth"/> or <see cref="Skin"/>.</summary>
    public List<string> Covers = new();
    /// <summary>kPa.</summary>
    public float Least, Most = 1000f;
    /// <summary>A cut or hole that does this much damage tears it there. 0: it never tears.</summary>
    public float TearsAt;
    /// <summary>Litres a second that each tear lets out of the tank worn with it.</summary>
    public float Leaks;

    /// <summary>The places where it is torn. Never changed in place: the list may be shared.</summary>
    [YamlIgnore] public List<string> Torn = new();

    public PressureProtectionComponent() { }

    public readonly bool MeantFor(string place) =>
        Covers.Contains(place) || place != PressureLimitsComponent.Mouth && Covers.Contains(Skin);

    public readonly bool Protects(string place) => MeantFor(place) && !Torn.Contains(place);
}
