using System.Numerics;

namespace Asswipe.Shared.Weapons.InternalSim;

/// <summary>Which 2D slice of the weapon frame a solver plane operates in.</summary>
public enum SimPlaneKind : byte
{
    /// <summary>Side cutaway: U = +Z (toward muzzle), V = +Y (up). Used for trigger, sear, hammer, slide/bolt, barrel, gas piston.</summary>
    SideYZ = 0,
    /// <summary>Top cutaway: U = +Z (toward muzzle), V = +X (right). Used for extractors, cross-bolts, side feeds, double-barrel splitters.</summary>
    TopXZ = 1,
    /// <summary>Front cross-section: U = +X (right), V = +Y (up). Used for revolver cylinders, rotary barrel clusters, locking bolt heads.</summary>
    FrontXY = 2,
}

public enum Joint2DKind : byte
{
    /// <summary>Revolute pin joint: anchors local point on BodyA to BodyB (or world/receiver if BodyB == -1), with optional min/max angle limits.</summary>
    Pin = 0,
    /// <summary>Prismatic rail joint: constrains BodyA to slide along Axis relative to BodyB/Receiver, with Min/Max hard stops and locked rotation.</summary>
    Rail = 1,
    /// <summary>Rigid distance link (connecting rod): keeps fixed Length between AnchorA on BodyA and AnchorB on BodyB (e.g. M1911 swinging barrel link).</summary>
    Rod = 2,
}

/// <summary>One convex 2D polygon shape in a rigid part's local (U, V) coordinates (metres, counter-clockwise winding).</summary>
public sealed class ConvexPoly2D
{
    public Vector2[] Vertices = [];
}

/// <summary>
/// One lightweight particle interaction node on a rigid part (e.g. Hammer striker face, Bolt cam ramp, Slide lug).
/// Only the exact spots where two parts physically interact need to be tracked — zero full-mesh collision needed!
/// </summary>
public sealed class ContactNode2D
{
    public string Label = string.Empty;
    public Vector2 LocalPos;
    public float Radius = 0.0045f;
    public uint LayerMask = 1u;
}

/// <summary>One physical rigid body inside a weapon's 2D mechanism plane.</summary>
public sealed class RigidPart2D
{
    public string Name = "Part";
    /// <summary>Optional 3D skeleton bone name driven by this body's displacement/angle.</summary>
    public string Bone = string.Empty;
    /// <summary>Mass in kg (0 = static receiver wall/stop).</summary>
    public float Mass = 0.05f;
    /// <summary>Rotational inertia in kg*m^2 (0 = rotation locked or auto-computed from shapes).</summary>
    public float Inertia;
    /// <summary>Bitmask of lateral X-slices this part occupies; two parts only collide if (A.LayerMask &amp; B.LayerMask) != 0.</summary>
    public uint LayerMask = 1u;
    /// <summary>Initial position in plane (U, V) metres.</summary>
    public Vector2 StartPos;
    /// <summary>Initial angle in radians.</summary>
    public float StartAngle;
    /// <summary>Linear/angular viscous damping (simulates oil/rail friction).</summary>
    public float LinearDamping = 3.0f;
    public float AngularDamping = 4.0f;
    /// <summary>Coulomb surface friction coefficient.</summary>
    public float Friction = 0.18f;
    /// <summary>Visual RGBA color in the Workshop cutaway.</summary>
    public Vector4 Color = new(0.70f, 0.75f, 0.82f, 1f);
    /// <summary>Optional visual cutaway 2D polygons (only used for SAT collision if <see cref="UsePolyCollision"/> is true).</summary>
    public List<ConvexPoly2D> Shapes = new();
    /// <summary>False by default: parts interact via lightweight <see cref="Nodes"/> + <see cref="BlockerConstraint2D"/>s (15x faster for 300 players!).</summary>
    public bool UsePolyCollision;
    /// <summary>Lightweight particle interaction nodes: only track the exact spots where this part pushes/hits another part!</summary>
    public List<ContactNode2D> Nodes = new();
    /// <summary>Optional center point-particle contact radius (m).</summary>
    public float ParticleRadius;
    /// <summary>True if this part is the player-pulled Trigger.</summary>
    public bool IsTrigger;
    /// <summary>Force (N) applied when the player pulls the trigger.</summary>
    public Vector2 TriggerPullForce = new(-28f, 0f);
    /// <summary>Local application point for trigger pull.</summary>
    public Vector2 TriggerPullPoint;
}

/// <summary>Physical kinematic joint (Pin, Rail, or Connecting Rod) constraining one or two rigid bodies.</summary>
public sealed class Joint2D
{
    public string Name = "Joint";
    public Joint2DKind Kind = Joint2DKind.Pin;
    public string BodyA = string.Empty;
    /// <summary>Empty = anchored to static Receiver frame.</summary>
    public string BodyB = string.Empty;
    public Vector2 AnchorA;
    public Vector2 AnchorB;
    /// <summary>Rail slide direction in BodyB/Receiver space.</summary>
    public Vector2 Axis = new(-1f, 0f);
    public float MinLimit = -0.1f;
    public float MaxLimit = 0.1f;
    public bool UseLimits = true;
    /// <summary>Rod fixed distance (m); if &lt;= 0, computed from initial positions.</summary>
    public float RodLength;
}

/// <summary>Physical Hooke's law spring anchored between two parts (or Part-to-Receiver), also rendered live via GPU spring shader.</summary>
public sealed class Spring2D
{
    public string Name = "Spring";
    public string BodyA = string.Empty;
    /// <summary>Empty = static Receiver frame.</summary>
    public string BodyB = string.Empty;
    public Vector2 AnchorA;
    public Vector2 AnchorB;
    public float Stiffness = 600f;
    public float Damping = 2.0f;
    public float FreeLength = 0.08f;
    /// <summary>Physical coil outer diameter (m) for procedural GPU spring rendering.</summary>
    public float Diameter = 0.010f;
    public float WireDiameter = 0.0012f;
    public float Coils = 12f;
    public bool CompressionOnly;
    public Vector3 Color = new(0.84f, 0.68f, 0.26f);
}

/// <summary>
/// A physical gas port along the barrel (or breech face at TriggerBulletZ == 0):
/// once the accelerating bullet passes <see cref="TriggerBulletZ"/>, barrel pressure pushes <see cref="TargetBody"/>.
/// </summary>
public sealed class GasPort2D
{
    public string Name = "GasPort";
    /// <summary>Bullet distance down the barrel (m) that uncovers this gas port (0 = direct breech blowback / short recoil).</summary>
    public float TriggerBulletZ;
    public string TargetBody = string.Empty;
    /// <summary>Local point on TargetBody where gas force acts.</summary>
    public Vector2 LocalPoint;
    /// <summary>Unit direction of gas push in plane coordinates (typically (-1, 0) = rearward).</summary>
    public Vector2 ForceDir = new(-1f, 0f);
    /// <summary>Effective piston / breech face area (m^2) scaling ChamberPressure (Pa) into Force (N).</summary>
    public float EffectiveArea = 0.00012f;
    /// <summary>World/plane location of the port hole for Workshop visualization.</summary>
    public Vector2 VisualPos;
}

/// <summary>Primer ignition sensor: when any body collides with this zone above MinImpactSpeed, chamber pressure ignites.</summary>
public sealed class PrimerSensor2D
{
    public string StrikerBody = "FiringPin";
    public Vector2 Position;
    public float Radius = 0.005f;
    public float MinImpactSpeed = 1.4f;
    public float PeakPressurePa = 320_000_000f; // ~320 MPa (5.56 / .45 peak chamber pressure)
    public float BarrelLengthM = 0.45f;
    public float BulletMassKg = 0.004f;
    public float BoreAreaM2 = 0.000025f;
}

public enum MotionMetric2D : byte
{
    /// <summary>Displacement along plane U (+Z forward toward muzzle on SideYZ/TopXZ, +X on FrontXY) relative to StartPos.</summary>
    DeltaU = 0,
    /// <summary>Displacement along plane V (+Y up on SideYZ/FrontXY, +X on TopXZ) relative to StartPos.</summary>
    DeltaV = 1,
    /// <summary>Rotation angle (radians) relative to StartAngle.</summary>
    DeltaAngle = 2,
}

/// <summary>
/// Conditional physical stop / lock / catch constraint ("Slide Lock", "Hammer Sear", "Thumb Safety", "Disconnector"):
/// Whenever <see cref="BlockerBody"/> sits inside [<see cref="ActiveMin"/>, <see cref="ActiveMax"/>],
/// <see cref="TargetBody"/> physically loses the ability to move past <see cref="LimitValue"/> in the blocked direction.
/// </summary>
public sealed class BlockerConstraint2D
{
    public string Name = "Lock";
    public string BlockerBody = string.Empty;
    public MotionMetric2D BlockerMetric = MotionMetric2D.DeltaV;
    /// <summary>BlockerBody metric range where the physical stop is IN THE WAY of TargetBody.</summary>
    public float ActiveMin = 0.002f;
    public float ActiveMax = 0.100f;

    public string TargetBody = string.Empty;
    public MotionMetric2D TargetMetric = MotionMetric2D.DeltaU;
    /// <summary>
    /// True = blocks TargetBody from going ABOVE LimitValue (e.g. SlideStop blocks Slide from moving forward toward 0 past -0.042m).
    /// False = blocks TargetBody from going BELOW LimitValue (e.g. Sear blocks Hammer from falling below cocked angle).
    /// </summary>
    public bool BlockUpper = true;
    /// <summary>Hard stop position/angle (m or rad, relative to TargetBody's StartPos/StartAngle).</summary>
    public float LimitValue;
    /// <summary>
    /// If true, this is a one-way ratchet/notch catch: TargetBody can pass freely in the opposite direction to get behind
    /// <see cref="LimitValue"/>, and once on the blocked side it cannot return until <see cref="BlockerBody"/> clears!
    /// </summary>
    public bool OneWayCatch = true;
    /// <summary>Optional visual anchor in plane (U, V) metres where the lock/sear notch sits.</summary>
    public Vector2 VisualPos;
    /// <summary>Optional: if true, when empty mag + bolt rearward, solver lifts BlockerBody automatically (last-round hold-open).</summary>
    public bool AutoEngageOnEmptyMag;
}

/// <summary>Cross-plane mechanical coupler: maps a 1-DOF motion from Plane A (e.g. Bolt Z or Trigger angle) to drive a body in Plane B.</summary>
public sealed class CrossPlaneCoupler
{
    public int SourcePlane;
    public string SourceBody = string.Empty;
    public bool SourceIsAngle;
    public int TargetPlane;
    public string TargetBody = string.Empty;
    public bool TargetIsAngle;
    public float Ratio = 1f;
    public float Offset;
}

/// <summary>One independent 2D planar physics simulation slice inside a weapon.</summary>
public sealed class SimPlaneBlueprint
{
    public string Name = "MainSide";
    public SimPlaneKind Kind = SimPlaneKind.SideYZ;
    /// <summary>Offset perpendicular to the plane (metres) for 3D cutaway placement.</summary>
    public float PlaneOffset;
    public List<RigidPart2D> Bodies = new();
    public List<Joint2D> Joints = new();
    public List<Spring2D> Springs = new();
    public List<GasPort2D> GasPorts = new();
    public List<BlockerConstraint2D> Blockers = new();
    public PrimerSensor2D? Primer;
    /// <summary>Rearward travel threshold of Bolt/Slide (m) that ejects a chambered case &amp; arms feed.</summary>
    public string BoltBody = string.Empty;
    public float EjectTravelM = 0.045f;
    public float FeedTravelM = 0.055f;
}

/// <summary>Complete multi-plane 2D internal rigid-body physics blueprint for a firearm.</summary>
public sealed class InternalSimBlueprint
{
    public string WeaponId = string.Empty;
    public List<SimPlaneBlueprint> Planes = new();
    public List<CrossPlaneCoupler> Couplers = new();
}
