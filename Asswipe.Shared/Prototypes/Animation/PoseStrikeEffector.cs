using System.Numerics;

namespace Asswipe.Shared.Prototypes.Animation;

/// <summary>A limb that lands a strike: its bone (the fist, foot, elbow, knee or head) and where it sits off the band's
/// point, in the body's frame (x right, y up, z forward; m). In a fight it converges on the opponent's vital spot plus this
/// offset (its turn comes from the look, not stored).</summary>
public sealed class PoseStrikeEffector
{
    public string Bone = string.Empty;
    public Vector3 Offset;
    /// <summary>From the bone (the hand) to the tip of the weapon it holds, in the body's frame, as posed. Not zero: the
    /// weapon's tip is what lands the blow, so <see cref="Offset"/> is the tip's offset from the band's point and the hand
    /// is sent to the vital spot plus the offset minus this. Zero: the bone itself lands it (fists, claws, feet).</summary>
    public Vector3 Tip;
    /// <summary>Authored grip-to-contact vector in rig space. Zero for old poses and bare limbs.</summary>
    public Vector3 BladeSpan;

    public Vector3 Extension(float length)
    {
        float authored = BladeSpan.Length();
        return authored > 1e-5f && length > 0f ? BladeSpan * (length / authored - 1f) : Vector3.Zero;
    }
}

