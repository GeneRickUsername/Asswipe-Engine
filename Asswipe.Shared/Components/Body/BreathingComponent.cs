using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Body;

/// <summary>
/// A body that breathes (<c>- type: Breathing</c>). BreathingSystem works out what its lungs get from the air at its head;
/// CirculationSystem loads the blood with it. A body without this never runs out of air.
/// </summary>
public struct BreathingComponent : IComponent
{
    /// <summary>The bone it breathes at, and how high (m) that is while the body has no bones to ask.</summary>
    public string HeadBone = "head";
    public float HeadHeight = 1.65f;
    /// <summary>Seconds between breaths being worked out.</summary>
    public float Interval = 1f;
    /// <summary>Most effort (all of the blood's oxygen = 1) it can be out of breath from.</summary>
    public float MostEffort = 1.5f;

    /// <summary>kW its body warms the room with while it breathes.</summary>
    public float GivesHeat = 0.1f;

    /// <summary>How long (s) a full breath lasts a body at rest that holds it, and how long it takes to fill the lungs again.</summary>
    public float HoldSeconds = 180f, RefillSeconds = 4f;
    /// <summary>Talking uses up a held breath this many times as fast as resting does.</summary>
    public float SpeakUse = 5f;
    /// <summary>It holds its breath when the air gives less than this share of a full one.</summary>
    public float HoldsBelow = 0.25f;
    /// <summary>Under this pressure (kPa) the breath is sucked out of a mouth that nothing covers.</summary>
    public float SuckedOut = 20f;
    /// <summary>A swimmer who stays up breathes this much higher (m), since they lift their head for it.</summary>
    public float SwimLift = 0.3f;

    /// <summary>How much of a full breath is left in the lungs (0..1), whether it holds that now, and how long (s) it lasts like this.</summary>
    [YamlIgnore] public float Held = 1f;
    [YamlIgnore] public bool Holding;
    [YamlIgnore] public float HeldSeconds;

    /// <summary>How much of the oxygen the body wants its lungs deliver (0..1): how well they work times <see cref="AirShare"/>.</summary>
    [YamlIgnore] public float Share = 1f;
    /// <summary>How much of a full breath the air gives (0..1).</summary>
    [YamlIgnore] public float AirShare = 1f;
    /// <summary>How hard it breathes: litres a minute its lungs would take in from good air.</summary>
    [YamlIgnore] public float Wants;
    /// <summary>Oxygen the limbs have spent and it has not yet breathed back, in the blood's saturation.</summary>
    [YamlIgnore] public float Effort;
    [YamlIgnore] public float Timer;

    public BreathingComponent() { }
}
