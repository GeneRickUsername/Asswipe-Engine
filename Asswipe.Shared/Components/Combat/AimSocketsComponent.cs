using System.Numerics;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Sockets on the character that aim its weapon (<c>- type: AimSockets</c>). Instead of baking aim angles into poses,
/// <c>FirearmViewSystem</c> places the weapon from these each frame:
///
/// <list type="bullet">
/// <item><b>Shoulder</b>: the hip-fire grip sits at <see cref="HipGrip"/> from it, in the aim's frame.</item>
/// <item><b>Eye</b> (the aim socket): aiming down sights puts the weapon's Sight socket on the line from the eye to the
/// aim point, <see cref="SightDistance"/> in front of the eye.</item>
/// <item>The weapon is turned so its <b>Muzzle</b> socket (hip fire) or Sight socket (aiming) points at the aim point,
/// and the hands follow through their grip and support sockets with the arm IK.</item>
/// </list>
///
/// Offsets are in the rig's orientation (+X left, +Y up, +Z forward), from the named bone.
/// </summary>
public struct AimSocketsComponent : IComponent
{
    public CharacterSocket Shoulder;
    public CharacterSocket Eye;
    /// <summary>Hip-fire grip from the shoulder socket, in the aim frame (+X right, +Y up, +Z along the aim).</summary>
    public Vector3 HipGrip;
    /// <summary>How far in front of the eye the sight sits when aiming down sights (m).</summary>
    public float SightDistance;
    /// <summary>Share of the firing arm's length the sight distance may use: the weapon comes back along the eye line when
    /// the arm can't reach it (aiming across the body, or up). Below 1 keeps the elbow from locking straight.</summary>
    public float ReachUse;
    /// <summary>The weapon converges on the aim point, but never on one nearer than this (m), so close targets don't twist it sideways.</summary>
    public float MinConvergence;

    public AimSocketsComponent()
    {
        Shoulder = new CharacterSocket { Bone = "upper_arm.R" };
        Eye = new CharacterSocket { Bone = "head", Offset = new Vector3(0f, 0.07f, 0.09f) };
        HipGrip = new Vector3(-0.12f, -0.18f, 0.4f);
        SightDistance = 0.5f;
        ReachUse = 0.94f;
        MinConvergence = 2.5f;
    }
}

/// <summary>A point on a character: a bone plus an offset in the rig's orientation.</summary>
public sealed class CharacterSocket
{
    public string Bone = string.Empty;
    public Vector3 Offset = Vector3.Zero;
}
