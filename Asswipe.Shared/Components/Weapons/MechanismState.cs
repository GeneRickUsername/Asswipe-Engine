namespace Asswipe.Shared.Components.Weapons;

/// <summary>Where every part of a gun's action is and how fast it goes (<c>MechanismSimulation</c>). It goes with the gun: from the hand to the item and back.</summary>
public sealed class MechanismState
{
    /// <summary>Travel (m) and speed (m/s) of each part of the definition's mechanism, in its order.</summary>
    public float[] X = [];
    public float[] V = [];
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
    /// <summary>A revolver's chambers, and which of them is under the hammer.</summary>
    public ChamberState[] Chambers = [];
    public int AtHammer;
}
