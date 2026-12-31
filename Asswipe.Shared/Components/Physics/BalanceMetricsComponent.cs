using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Physics;

/// <summary>
/// What CapturePointStepSystem measured this step and the catch step it is taking. World axes, metres,
/// places counted from <see cref="From"/>; "XZ" means on the
/// ground plane (perpendicular to gravity).
/// </summary>
public struct BalanceMetricsComponent : IComponent
{
    /// <summary>What the places below are measured from: where the physics simulation counts from.</summary>
    [YamlIgnore] public Vector3D<double> From;
    [YamlIgnore] public Vector3 CoMPosition;
    [YamlIgnore] public Vector3 CoMVelocity;
    /// <summary>Instantaneous Capture Point on the ground (Pratt &amp; Goswami, Eq. 10).</summary>
    [YamlIgnore] public Vector3 CapturePoint;
    /// <summary>Middle of the feet on the ground (the Base of Support's centre).</summary>
    [YamlIgnore] public Vector3 SupportPolygonCenter;
    /// <summary>Pelvis height over the floor as a share of its standing height.</summary>
    [YamlIgnore] public float PelvisHeightRatio;
    /// <summary>Lean of the trunk (pelvis to chest) off vertical, degrees.</summary>
    [YamlIgnore] public float PelvisTiltAngle;
    /// <summary>Recovery is still physically possible (FallAndRecoveryStateSystem).</summary>
    [YamlIgnore] public bool IsRecoverable;
    [YamlIgnore] public SwingFoot ActiveSwingFoot;

    /// <summary>Section III tier the Capture Point is in this step.</summary>
    [YamlIgnore] public BalanceStrategy Strategy;
    /// <summary>How far the Capture Point is outside the Base of Support (m; 0 inside).</summary>
    [YamlIgnore] public float CaptureError;
    /// <summary>Distance from the Capture Point to the Base of Support's centre (m).</summary>
    [YamlIgnore] public float CaptureDistance;
    /// <summary>Most a single step can reach from the stance foot (m).</summary>
    [YamlIgnore] public float StepReach;
    /// <summary>Centre-of-mass height over the floor (z0 of the pendulum), and the floor height under it.</summary>
    [YamlIgnore] public float CoMHeight;
    [YamlIgnore] public float GroundHeight;
    /// <summary>Unit up (against gravity) and gravity's magnitude.</summary>
    [YamlIgnore] public Vector3 Up;
    [YamlIgnore] public float Gravity;
    /// <summary>Pelvis angular velocity (rad/s, world).</summary>
    [YamlIgnore] public Vector3 PelvisAngularVelocity;
    /// <summary>Seconds the centre of mass has been at rest over the feet.</summary>
    [YamlIgnore] public float RestTime;
    /// <summary>Seconds since the balance started.</summary>
    [YamlIgnore] public float Time;

    [YamlIgnore] public BalanceFoot Left;
    [YamlIgnore] public BalanceFoot Right;

    /// <summary>The swing in progress: where it lifted from, where it is going (follows the Capture Point), progress 0..1 and
    /// how long the whole swing takes (s, from the distance; not a gait timer).</summary>
    [YamlIgnore] public Vector3 SwingStart;
    [YamlIgnore] public Vector3 SwingTarget;
    [YamlIgnore] public float SwingProgress;
    [YamlIgnore] public float SwingDuration;
    /// <summary>Seconds the swing has held high because the foot was still short of its target.</summary>
    [YamlIgnore] public float SwingHold;
    /// <summary>Catch steps taken in this balance (tests, debug).</summary>
    [YamlIgnore] public int Steps;
    /// <summary>Share of the leg chains the balance owns (0..1), blended over the base pose.</summary>
    [YamlIgnore] public float LegWeight;
    /// <summary>The support prism (BracingSystem): the grounded feet's footprint pushed along the opposite of the net force
    /// (gravity alone: straight up). The centre of mass is inside it or not; only inside does the body brace and damp.</summary>
    [YamlIgnore] public bool InSupport;
    /// <summary>The prism's axis (unit, pointing up and away from the push) and the CoM's smoothed horizontal acceleration.</summary>
    [YamlIgnore] public Vector3 SupportAxis;
    [YamlIgnore] public Vector3 CoMAcceleration;
    [YamlIgnore] public Vector3 PrevCoMVelocity;
    /// <summary>Where the CoM falls on the floor along the prism axis (XZ), and how far outside the footprint (m).</summary>
    [YamlIgnore] public Vector3 SupportProjection;
    [YamlIgnore] public float SupportOutside;
    /// <summary>Speed (m/s) bracing along the thighs and muscular damping took out of the CoM over the last second, and in all.</summary>
    [YamlIgnore] public float BracedSpeed;
    [YamlIgnore] public float DampedSpeed;

    /// <summary>Counts the places it remembers from somewhere else. A foot that hasn't stood yet stays at zero.</summary>
    public void CountFrom(in Vector3D<double> from)
    {
        if (from == From) return;
        Vector3 by = (From - from).ToFloat();
        From = from;
        CoMPosition += by;
        CapturePoint += by;
        SupportPolygonCenter += by;
        SupportProjection += by;
        SwingStart += by;
        SwingTarget += by;
        Left.Move(by);
        Right.Move(by);
        GroundHeight += Vector3.Dot(by, Up);
    }
}

