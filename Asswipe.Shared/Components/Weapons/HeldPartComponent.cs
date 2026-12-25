using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Weapons;

/// <summary>On a character who has a working part of the gun in hand and moves it: which one, and where it is taken.</summary>
[NotReplicated]
public struct HeldPartComponent : IComponent
{
    public int Part;
    /// <summary>Metres from home.</summary>
    public float At;
    /// <summary>Seconds since it was taken: the hand gets there in that time.</summary>
    public float Seconds;
}
