namespace Asswipe.Shared.Components.Weapons;

/// <summary>Receiver 2-style physical firearm malfunction states driven by 1D bolt/case kinematics.</summary>
public enum JamKind : byte
{
    None = 0,
    /// <summary>Round wedged on the feed ramp short of battery — clear via Tap-Rack.</summary>
    FailureToFeed,
    /// <summary>Spent case caught in the ejection port — clear by racking past eject or flicking clear.</summary>
    Stovepipe,
    /// <summary>Spent case remained in chamber after firing.</summary>
    FailureToExtract,
    /// <summary>Chamber occupied while a second round stripped from magazine — drop mag, rack clear, reinsert.</summary>
    DoubleFeed,
}

/// <summary>Where every part of a gun's action is and how fast it goes (<c>MechanismSimulation</c>). It goes with the gun: from the hand to the item and back.</summary>
public sealed class MechanismState
{
    /// <summary>Travel (m) and speed (m/s) of each part of the definition's mechanism, in its order.</summary>
    public float[] X = [];
    public float[] V = [];
    /// <summary>2nd clearance axis (m) and speed (m/s) so parts can slide out of each other's way (2D mechanics).</summary>
    public float[] Y = [];
    public float[] Vy = [];
    /// <summary>True when conflicting Push/Pull/Stop constraints fight each other past tolerance (physical bind / overconstraint).</summary>
    public bool Overconstrained;
    /// <summary>Index of the binding part when <see cref="Overconstrained"/> is true, else -1.</summary>
    public int OverconstrainedPart = -1;
    /// <summary>Maximum unresolved constraint conflict (m) during the last substep.</summary>
    public float OverconstraintResidual;
    /// <summary>One bit for each link: a sear or a hold-open that is holding its part now.</summary>
    public uint Holding;
    /// <summary>One bit for each link: a disconnector that is off its sear, or a pawl that has slipped, until the trigger is let out.</summary>
    public uint Off;
    /// <summary>One bit for each link: a cylinder's hand that is ready to turn it.</summary>
    public uint Ready;
    /// <summary>Seconds since the last primer went, or under 0 when the gas has long gone.</summary>
    public float SinceShot = -1f;
    /// <summary>Seconds the finger stays on the trigger after a short press.</summary>
    public float FingerLeft;
    /// <summary>Time not simulated yet (less than one step).</summary>
    public float Left;
    /// <summary>Nothing moves and no hand is on it.</summary>
    public bool Still;
    /// <summary>Place in the definition's selector.</summary>
    public int Selector;
    /// <summary>Current physical malfunction obstructing the bolt/slide.</summary>
    public JamKind Jam;
    /// <summary>Bolt/slide travel position (m) where the jammed case/round wedges the action.</summary>
    public float JamAt;
    /// <summary>Accumulated carbon fouling (0..1); increases slide friction slightly and raises short-stroke/jam risk.</summary>
    public float Fouling;
    /// <summary>A revolver's chambers, and which of them is under the hammer.</summary>
    public ChamberState[] Chambers = [];
    public int AtHammer;
    /// <summary>Currently indexed barrel for multi-barrel Rotary/Alternating/Volley weapons.</summary>
    public int ActiveBarrel;
    /// <summary>Per-part stop re-arm bitmasks (3mm hysteresis) to prevent looping audio when held against a stop.</summary>
    public uint FrontStopArmed = uint.MaxValue;
    public uint RearStopArmed = uint.MaxValue;
    /// <summary>Impact velocity (m/s) and moving mass (kg) of the most recent stop event for velocity-scaled mechanical audio.</summary>
    public float LastImpactSpeed = 1.5f;
    public float LastImpactMass = 0.25f;
}
