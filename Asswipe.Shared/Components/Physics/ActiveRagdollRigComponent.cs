using System.Numerics;
using BepuPhysics;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Physics;

/// <summary>
/// The Bepu bodies and joint servos of a rig's active ragdoll, by <see cref="ActiveRagdollJoint"/>, and the servo settings
/// the balance systems want this step. RagdollSystem builds the bodies and fills the handles; ImpactComplianceSystem and
/// FallAndRecoveryStateSystem set the spring frequencies and force scale; RagdollSystem applies them to each joint's
/// <c>AngularServo</c> (<c>Solver.ApplyDescription</c>) along with the pose + FABRIK target. Added at runtime.
/// </summary>
public struct ActiveRagdollRigComponent : IComponent
{
    /// <summary>The balance owns the rig (a stumble or other self-preservation is running).</summary>
    [YamlIgnore] public bool Balancing;
    /// <summary>The bodies exist and the handles below are valid this step.</summary>
    [YamlIgnore] public bool Bound;

    /// <summary>Body of each joint's child bone (the pelvis: the root body).</summary>
    [YamlIgnore] public BodyHandle[] Bodies;
    /// <summary>The joint's muscle <c>AngularServo</c> (the pelvis: the one-body upright servo).</summary>
    [YamlIgnore] public ConstraintHandle[] Servos;
    /// <summary>Which entries of <see cref="Bodies"/> / <see cref="Servos"/> exist.</summary>
    [YamlIgnore] public bool[] Has;

    /// <summary>Spring frequency (Hz) each joint's servo runs at this step.</summary>
    [YamlIgnore] public float[] Frequency;
    /// <summary>Per-joint servo force floor (NÂ·m): a leg carrying the body's weight needs more than its own limb's mass
    /// sets (CapturePointStepSystem raises the stance leg's).</summary>
    [YamlIgnore] public float[] Support;
    /// <summary>Servo damping ratio for every joint.</summary>
    [YamlIgnore] public float DampingRatio;
    /// <summary>Scale on every servo's <c>MaximumForce</c> (0..1): near zero once it has collapsed, ramping back to get up.</summary>
    [YamlIgnore] public float ForceScale;
    /// <summary>Scale on the pelvis upright servo (0..1): softened by heavy impacts.</summary>
    [YamlIgnore] public float UprightScale;

    /// <summary>Standing measures taken when the balance starts: pelvis height over the floor, leg length (hip to ankle),
    /// arm length (shoulder to hand) and ankle height over the sole (m).</summary>
    [YamlIgnore] public float StandingPelvisHeight;
    [YamlIgnore] public float LegLength;
    [YamlIgnore] public float ArmLength;
    [YamlIgnore] public float AnkleHeight;

    public static ActiveRagdollRigComponent Create() => new()
    {
        Bodies = new BodyHandle[(int)ActiveRagdollJoint.Count],
        Servos = new ConstraintHandle[(int)ActiveRagdollJoint.Count],
        Has = new bool[(int)ActiveRagdollJoint.Count],
        Frequency = new float[(int)ActiveRagdollJoint.Count],
        Support = new float[(int)ActiveRagdollJoint.Count],
        DampingRatio = 1f,
        ForceScale = 1f,
        UprightScale = 1f
    };

    public readonly bool TryBody(ActiveRagdollJoint joint, out BodyHandle body)
    {
        body = default;
        if (!Bound || Has == null || !Has[(int)joint]) return false;
        body = Bodies[(int)joint];
        return true;
    }
}

