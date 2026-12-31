using System.Numerics;

namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>
/// One moving part of a weapon's action. It has a single way to go, from home (0) to the end of its travel, and a spring that
/// pushes it home. Everything is in metres and kilograms: a turning part counts the arc at <see cref="Arm"/>.
/// </summary>
public sealed class MechanismPart
{
    public string Name = "Part";
    /// <summary>The bone of the weapon's skeletal mesh it moves; empty = nothing to see.</summary>
    public string Bone = string.Empty;
    public MechanismMotion Motion = MechanismMotion.Slide;
    /// <summary>The way it goes from home, in the weapon's frame (Slide), or what it turns about (Turn, right-hand rule).</summary>
    public Vector3 Axis = -Vector3.UnitZ;
    /// <summary>How far it can go (m).</summary>
    public float Travel = 0.01f;
    /// <summary>Turning parts: how far from the pin the travel is counted (m).</summary>
    public float Arm = 0.02f;
    /// <summary>Moving mass (kg).</summary>
    public float Mass = 0.02f;
    /// <summary>The return spring (N/m), and how hard it already pushes at home (N).</summary>
    public float Spring;
    public float Preload;
    /// <summary>Friction (N s/m).</summary>
    public float Damping;
    /// <summary>Share of its speed it keeps when it hits either end.</summary>
    public float Bounce;
    /// <summary>The manual safety holds it still.</summary>
    public bool SafetyLocks;
    /// <summary>Optional 2nd clearance axis (2D mechanics: allows a sear, barrel lug, or transfer bar to slide out of another part's way).</summary>
    public Vector3 AxisY = Vector3.UnitY;
    /// <summary>Maximum 2nd-axis clearance travel (m); 0 = pure 1D part.</summary>
    public float TravelY;
    /// <summary>Return spring stiffness on the 2nd clearance axis (N/m).</summary>
    public float SpringY = 200f;
    /// <summary>
    /// Optional coupled 3D cam keyframes indexed by 1D travel <c>At</c> (metres).
    /// Enables compound motions like Browning tilting-barrel drop/tilt/twist or rotating bolt-head cam tracks
    /// while preserving pure 1D kinematics.
    /// </summary>
    public List<MechanismCamKey> Cam = new();

    /// <summary>Radians or metres for a travelled distance.</summary>
    public float Amount(float x) => Motion == MechanismMotion.Turn ? x / MathF.Max(1e-4f, Arm) : x;
}

/// <summary>One coupled translation + Euler rotation keyframe along a part's 1D travel.</summary>
public sealed class MechanismCamKey
{
    /// <summary>1D travel coordinate (metres) where this keyframe applies.</summary>
    public float At;
    /// <summary>Additional local translation offset (metres) at <see cref="At"/>.</summary>
    public Vector3 Move;
    /// <summary>Local Euler rotation (pitch X, yaw Y, roll/twist Z in degrees) at <see cref="At"/>.</summary>
    public Vector3 Tilt;
}
