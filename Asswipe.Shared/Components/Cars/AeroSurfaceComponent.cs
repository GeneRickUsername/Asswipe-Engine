using System.Numerics;
using Asswipe.Shared.Weapons;

namespace Asswipe.Shared.Components.Cars;

/// <summary>Primary flight control axis driven by an aerodynamic surface.</summary>
public enum AeroControlRole : byte
{
    None = 0,
    Aileron,
    Elevator,
    Rudder
}

/// <summary>
/// Lifting &amp; control airfoil surface (main wing, delta wing, horizontal stabilizer, vertical tail fin).
/// Computes lift, drag, stall, and control torque in <see cref="Asswipe.Shared.Systems.Cars.AeroFlightSystem"/>
/// and contributes to the live Center of Lift (CoL) overlay in the Factory Floor.
/// </summary>
public struct AeroSurfaceComponent : IComponent
{
    /// <summary>Planform lifting area (m^2).</summary>
    public float WingArea;
    /// <summary>Lift curve slope per radian (thin airfoil ~ 2*pi, finite wing ~ 4.2..5.2).</summary>
    public float LiftSlope;
    /// <summary>Zero-lift parasitic drag coefficient.</summary>
    public float DragCoeff;
    /// <summary>Angle of attack (degrees) where airflow separates and lift peaks.</summary>
    public float StallAngleDeg;
    /// <summary>Flight control role (None, Aileron, Elevator, Rudder).</summary>
    public AeroControlRole ControlRole;
    /// <summary>Maximum control surface deflection (degrees).</summary>
    public float MaxDeflectionDeg;
    /// <summary>Local normal perpendicular to the lifting plane (+Y for wings, +X for vertical fins).</summary>
    public Vector3 LiftNormal;
    /// <summary>Local chord direction pointing toward the leading edge.</summary>
    public Vector3 ChordAxis;
    /// <summary>Visual box/wing dimensions (m) for Factory Floor &amp; procedural wing rendering.</summary>
    public Vector3 VisualSize;
    /// <summary>Current control surface deflection (-1..1).</summary>
    public float Deflection;

    public AeroSurfaceComponent()
    {
        WingArea = 4.0f;
        LiftSlope = 4.6f;
        DragCoeff = 0.045f;
        StallAngleDeg = 18f;
        ControlRole = AeroControlRole.None;
        MaxDeflectionDeg = 22f;
        LiftNormal = Vector3.UnitY;
        ChordAxis = -Vector3.UnitZ;
        VisualSize = new Vector3(2.8f, 0.14f, 1.35f);
        Deflection = 0f;
    }
}

/// <summary>
/// Aircraft propeller or jet engine nacelle generating forward thrust along <see cref="ThrustAxis"/>.
/// Contributes to the live Center of Thrust (CoT) overlay in the Factory Floor.
/// </summary>
public struct AeroPropulsorComponent : IComponent
{
    /// <summary>Maximum sea-level thrust (Newtons).</summary>
    public float MaxThrustN;
    /// <summary>Local thrust direction (default -Z forward).</summary>
    public Vector3 ThrustAxis;
    /// <summary>True for rocket/ion/RCS thrusters that operate in vacuum; false for air-breathing props/jets.</summary>
    public bool WorksInVacuum;
    /// <summary>Current throttle setting (0..1).</summary>
    public float Throttle;
    /// <summary>Current visual propeller/turbine RPM.</summary>
    public float SpinRpm;

    public AeroPropulsorComponent()
    {
        MaxThrustN = 9500f;
        ThrustAxis = -Vector3.UnitZ;
        WorksInVacuum = false;
        Throttle = 0f;
        SpinRpm = 0f;
    }
}

/// <summary>
/// Unified Metaball / SDF hull skin &amp; floater-blending settings shared across Cars, Tanks, Mechs, Aircraft, and Spacecraft.
/// Smoothly wraps fenders, armor fairings, wings, canopies, airlocks, and engine nacelles onto the vehicle's structural spine.
/// </summary>
public struct HullMetaballComponent : IComponent
{
    /// <summary>Smooth-min metaball fillet radius (m) where attached parts join the chassis/fuselage.</summary>
    public float BlendRadius;
    /// <summary>Floater seam normal-transfer strength (0..1) for attached fairings, fenders, and wing roots.</summary>
    public float FloaterBlend;
    /// <summary>Fabrication aesthetic (Stamped sheet-metal, Machined billet, or Grown organic).</summary>
    public ShellSpineStyle Style;

    public HullMetaballComponent()
    {
        BlendRadius = 0.22f;
        FloaterBlend = 0.85f;
        Style = ShellSpineStyle.Stamped;
    }
}

/// <summary>
/// Metaball / SDF fuselage skin &amp; floater-blending settings for modular aircraft hulls.
/// Smoothly wraps the cockpit, wing roots, tail boom, and engine nacelles into one cohesive airframe.
/// </summary>
public struct FuselageMetaballComponent : IComponent
{
    /// <summary>Smooth-min metaball fillet radius (m) where wings, canopy, and tail join the fuselage.</summary>
    public float BlendRadius;
    /// <summary>Floater seam normal-transfer strength (0..1) for attached fairings and wing roots.</summary>
    public float FloaterBlend;
    /// <summary>Fabrication aesthetic (Stamped sheet-metal, Machined billet, or Grown organic).</summary>
    public ShellSpineStyle Style;

    public FuselageMetaballComponent()
    {
        BlendRadius = 0.24f;
        FloaterBlend = 0.85f;
        Style = ShellSpineStyle.Stamped;
    }
}
