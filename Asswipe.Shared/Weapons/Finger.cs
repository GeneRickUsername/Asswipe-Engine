using System.Numerics;
using Asswipe.Shared.Components.IK;

namespace Asswipe.Shared.Weapons;

/// <summary>A finger as <see cref="FingerFit"/> takes it: its joints from the knuckle out, in the hand bone's axes and metres.</summary>
public sealed class Finger
{
    /// <summary>The knuckle, and the turn of the bone it hangs on.</summary>
    public Vector3 Knuckle;
    public Quaternion Above = Quaternion.Identity;
    /// <summary>From each joint to the next, and from the last one to the fingertip, in the joint's own axes.</summary>
    public Vector3[] Bones = [];
    /// <summary>Each joint's own turn at rest, with the finger open, and with it shut.</summary>
    public Quaternion[] Rest = [], Open = [], Shut = [];
    public IKJointConstraintComponent[] Limits = [];
    public float Radius = 0.008f;
    /// <summary>Where the pad has to go (the trigger); null: the weapon's nearest surface.</summary>
    public Vector3? Target;
}
