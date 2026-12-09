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

/// <summary>
/// Per-bone softness (Overgrowth, <i>Animation Bootcamp</i> 12:47): every listed bone carries a little spring, so it
/// wobbles behind the animated pose when the body accelerates, turns, lands, or changes animation. The tip of each bone is
/// a point mass sprung toward where the final pose (after IK) puts it; the bone swings to point at it. Parents go first, so
/// a soft upper arm carries its forearm along. Applied on top of everything (ClientSecondaryMotionSystem), so the soft
/// bones always follow the chest look, the acceleration tilt and the keys; they only lag a little behind them.
/// </summary>
public struct SecondaryMotionComponent : IComponent
{
    public List<SoftBone> Bones;
    /// <summary>Spring frequency of a bone with softness 0 (Hz).</summary>
    public float StiffFrequency;
    /// <summary>Spring frequency of a bone with softness 1 (Hz).</summary>
    public float SoftFrequency;
    /// <summary>Damping ratio of every bone spring (below 1 overshoots: the wobble).</summary>
    public float DampingRatio;
    /// <summary>Largest angle a bone may trail its animated direction by (degrees).</summary>
    public float MaxAngle;
    /// <summary>Overall scale on every softness (0 turns it off).</summary>
    public float Weight;
    /// <summary>
    /// How much of the whole body's own travel the soft bones feel (0..1). 0: the springs ride along with the character
    /// and only react to the animation itself (the keys changing, the chest turning). 1: they trail behind in world space,
    /// so a running body drags its arms back by its speed, which reads as jiggle. A little keeps starts and stops alive.
    /// </summary>
    public float Inertia;

    public SecondaryMotionComponent()
    {
        Bones = new List<SoftBone>();
        StiffFrequency = 14f;
        SoftFrequency = 3.2f;
        DampingRatio = 0.45f;
        MaxAngle = 35f;
        Weight = 1f;
        Inertia = 0.15f;
    }
}
