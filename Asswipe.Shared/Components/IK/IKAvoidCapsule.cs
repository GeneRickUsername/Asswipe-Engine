using System.Numerics;

namespace Asswipe.Shared.Components.IK;

/// <summary>
/// A body volume IK limbs keep out of (see <see cref="FabrikChainSpec.AvoidBody"/>): a capsule from
/// <see cref="StartBone"/> + <see cref="StartOffset"/> to <see cref="EndBone"/> + <see cref="EndOffset"/>. Offsets are in
/// the rig's local orientation (metres); an empty bone name makes the offset a rig-local position. It follows the bones,
/// so it bends with the spine.
/// </summary>
public struct IKAvoidCapsule
{
    public string Name;
    public string StartBone;
    public Vector3 StartOffset;
    public string EndBone;
    public Vector3 EndOffset;
    public float Radius;
}
