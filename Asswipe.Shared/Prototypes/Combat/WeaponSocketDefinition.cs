using System.Numerics;

namespace Asswipe.Shared.Prototypes.Combat;

public sealed class WeaponSocketDefinition
{
    /// <summary>Bone of the weapon's skeletal mesh the socket is attached to (empty: the weapon's root).</summary>
    public string Bone = string.Empty;
    public string Name = "Socket";
    public string MeleeGraph = string.Empty;
    public WeaponSocketKind Kind = WeaponSocketKind.Custom;
    /// <summary>In the weapon's frame (m).</summary>
    public Vector3 Position;
    /// <summary>In the weapon's frame. Quaternion [x, y, z, w] or Euler degrees [pitch, yaw, roll].</summary>
    public Quaternion Rotation = Quaternion.Identity;
    /// <summary>
    /// The socket of the hand that goes on it (HandSockets on the body: "Palm", "Fingers", "Pinch"): both frames line up, +Z out of
    /// the skin and into the weapon, +Y the way the fingers point. Empty = the hand's old one, in the middle of the fist.
    /// </summary>
    public string Hand = string.Empty;
    /// <summary>How far off the weapon the fingers of that hand stay (m): for a hand that goes round the other one.</summary>
    public float FingerGap;
}

