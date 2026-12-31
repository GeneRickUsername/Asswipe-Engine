namespace Asswipe.Shared.Weapons;

/// <summary>What the hands do to a gun's action for one frame: the finger on the trigger, and one part taken to a place.</summary>
public readonly record struct MechanismHand(bool Finger, int Part, float Target)
{
    public static readonly MechanismHand None = new(false, -1, 0f);
}
