using System.Numerics;
using Asswipe.Shared.Network;

namespace Asswipe.Shared.Components.Weapons;

/// <summary>On a character who has a working part of the gun in hand and moves it: which one, and where it is taken.</summary>
[NotReplicated]
public struct HeldPartComponent : IComponent
{
    public int Part;
    public Entity Item;
    public string? SupportName;
    /// <summary>In <see cref="Part"/>: not a part, but the place where the off hand supports the gun.</summary>
    public const int Support = -2;
    /// <summary>The hand stays there with the gun down from the eyes, until the gun comes up again or the hand or the gun is needed for something else.</summary>
    public bool Stays;
    /// <summary>The mouse button that took it has been let go since, so it is the trigger's again.</summary>
    public bool ButtonUp;
    /// <summary>Metres from home.</summary>
    public float At;
    /// <summary>How far the hand is past the end of the part's way: over 0 beyond its travel, under 0 before its home (m).</summary>
    public float Over;
    /// <summary>Where the hand is on the gun, and which way the part goes there, in the gun's frame.</summary>
    public Vector3 Where, Way;
    /// <summary>Seconds since it was taken: the hand gets there in that time.</summary>
    public float Seconds;
}
