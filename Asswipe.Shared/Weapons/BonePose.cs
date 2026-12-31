using System.Numerics;

namespace Asswipe.Shared.Weapons;

/// <summary>How a weapon's bone is moved from rest, in the weapon's axes.</summary>
public readonly record struct BonePose(Vector3 Move, Quaternion Turn, bool Hidden = false, float Stretch = 1f)
{
    public static readonly BonePose Rest = new(Vector3.Zero, Quaternion.Identity);
}
