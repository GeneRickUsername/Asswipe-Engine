using System.Numerics;

namespace Asswipe.Shared.Components.Animation;

/// <summary>One soft bone of <see cref="SecondaryMotionComponent"/>.</summary>
public struct SoftBone
{
    /// <summary>Bone name on the rig.</summary>
    public string Bone;
    /// <summary>0 = rigid (exactly the animated pose), 1 = as loose as <see cref="SecondaryMotionComponent.SoftFrequency"/>.</summary>
    public float Softness;
}

