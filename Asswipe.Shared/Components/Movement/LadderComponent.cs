using System.Numerics;
using Asswipe.Shared.Network;
using Silk.NET.Maths;

namespace Asswipe.Shared.Components.Movement;

/// <summary>
/// Marks a climbable ladder (stationary building, moving ship, or vehicle) as first-class, low-stamina,
/// zero-slip 4-point holds for <see cref="Asswipe.Shared.Systems.Movement.ScrambleMovementSystem"/>.
/// </summary>
public struct LadderComponent : IComponent
{
    /// <summary>Local bottom center of the ladder relative to the entity's transform.</summary>
    public Vector3 LocalBottom;
    /// <summary>Local top center of the ladder relative to the entity's transform.</summary>
    public Vector3 LocalTop;
    /// <summary>Local outward normal facing the climber.</summary>
    public Vector3 Facing;
    /// <summary>Vertical spacing between rungs (m).</summary>
    public float RungSpacing;
    /// <summary>Ladder rail width (m).</summary>
    public float Width;
    /// <summary>Vertical climb speed (m/s) along rungs.</summary>
    public float ClimbSpeed;

    public LadderComponent()
    {
        LocalBottom = Vector3.Zero;
        LocalTop = new Vector3(0f, 3.0f, 0f);
        Facing = Vector3.UnitZ;
        RungSpacing = 0.32f;
        Width = 0.48f;
        ClimbSpeed = 2.6f;
    }
}

/// <summary>Mechanical category of a 3D climbing/truss hold, governing its grip multiplier and slip failure mode.</summary>
public enum HoldKind : byte
{
    Generic = 0,
    /// <summary>Cylindrical truss strut, pole, or ladder rung (1.35x omnidirectional mechanical wrap).</summary>
    WrapBar = 1,
    /// <summary>Positive rim, cockpit coaming, or deep rail (1.10x downward/outward hold).</summary>
    JugRim = 2,
    /// <summary>Horizontal ledge lip or crimp edge (0.85x; vulnerable to outward pull).</summary>
    LedgeEdge = 3,
    /// <summary>Flat/angled horizontal girder top or step (1.0x support).</summary>
    FlatTop = 4,
    /// <summary>Smooth/sloped friction patch (0.45x; fails sharply outside Coulomb friction cone).</summary>
    Sloper = 5,
    /// <summary>Opposing wall chimney brace (1.05x compression).</summary>
    ChimneyWall = 6,
    /// <summary>Proximal knee or elbow hook/brace on a girder or truss chord (1.20x, zero forearm fatigue!).</summary>
    ProximalBrace = 7,
}

/// <summary>Active Stage 5C slip &amp; automatic reflexive flail-to-catch recovery state.</summary>
public enum ClimbSlipState : byte
{
    Stable = 0,
    /// <summary>A single low-margin limb slipped; remaining contacts absorb torque spike.</summary>
    SingleLimbSlip = 1,
    /// <summary>All load-bearing purchase lost; automatic visuomotor reach-to-catch flail for ~0.45s before free fall.</summary>
    FlailToCatch = 2,
    /// <summary>Flailing hand caught a lower bar/ledge; absorbing dynamic shock stretch &amp; pendulum swing.</summary>
    ShockCatch = 3,
}

/// <summary>Active 3D truss traversal posture.</summary>
public enum TrussPosture : byte
{
    ExteriorClimb = 0,
    /// <summary>Low-profile threading inside a 3D steel truss/girder bay using elbows, knees, hands, and feet.</summary>
    TrussInteriorCrawl = 1,
    /// <summary>Hanging under a horizontal beam/chord with hands gripping and knees/ankles hooked over the beam.</summary>
    UnderBeamSloth = 2,
}

/// <summary>One independent hand, foot, knee, or elbow contact point in 8-contact Scramble/Truss traversal.</summary>
public struct ScrambleHold
{
    public bool Valid;
    public Vector3D<double> WorldPoint;
    /// <summary>Previous hold world position while this limb is stepping (<see cref="StepProgress"/> &lt; 1).</summary>
    public Vector3D<double> PrevWorldPoint;
    /// <summary>0..1 stepping arc progress (1 = firmly planted on <see cref="WorldPoint"/>).</summary>
    public float StepProgress;
    public Vector3 Normal;
    /// <summary>Entity this hold is anchored to (for tracking moving vehicles/ships in local space).</summary>
    public Entity Anchor;
    /// <summary>Hold position in <see cref="Anchor"/>'s local space when <see cref="Anchor"/> is alive.</summary>
    public Vector3 LocalOffset;
    public bool IsLadder;
    public HoldKind Kind;
}

/// <summary>Runtime 8-contact limb hold, external-force grip stability, and automatic slip/flail state for <see cref="Asswipe.Shared.Systems.Movement.ScrambleMovementSystem"/>.</summary>
[NotReplicated]
public struct ScrambleStateComponent : IComponent
{
    public ScrambleHold HandL;
    public ScrambleHold HandR;
    public ScrambleHold FootL;
    public ScrambleHold FootR;
    /// <summary>Proximal knee &amp; elbow structural contacts (Stage 5C: first-class load bearers inside trusses &amp; sloth crawls!).</summary>
    public ScrambleHold KneeL;
    public ScrambleHold KneeR;
    public ScrambleHold ElbowL;
    public ScrambleHold ElbowR;

    /// <summary>Index (0=HandL, 1=HandR, 2=FootL, 3=FootR) of the single limb currently stepping, or -1 if all planted.</summary>
    public int ActiveStepLimb;
    /// <summary>Active ladder entity when climbing rungs, else <see cref="Entity.Null"/>.</summary>
    public Entity ActiveLadder;
    /// <summary>True when opposing walls are braced simultaneously (chimneying).</summary>
    public bool ChimneyBraced;
    /// <summary>Active 3D truss traversal posture (exterior climb, interior elbow-knee crawl, or under-beam sloth).</summary>
    public TrussPosture Posture;
    /// <summary>Cooldown (s) between Climbing skill slip checks on non-ladder holds.</summary>
    public float SkillCheckTimer;
    /// <summary>Brief cooldown (s) after kicking off a scramble before auto-re-engaging.</summary>
    public float ReengageCooldown;

    // --- Stage 5C External-Force Grip Stability & Forearm Occlusion Fatigue ---
    /// <summary>0..1 forearm grip stamina (drains under high load ratios when hanging by hands; restored when feet/knees bear load).</summary>
    public float GripStamina;
    /// <summary>Current external-load / grip-capacity ratio (&gt; 1.0 begins peeling weakest contacts off!).</summary>
    public float LoadRatio;
    /// <summary>Effective external force vector in character space (gravity - shipAccel + wind + stream) driving visible pendulum body stream!</summary>
    public Vector3 ExternalForceChar;
    /// <summary>Tracked previous world anchor position &amp; velocity for computing real moving-ship/vehicle G-force acceleration.</summary>
    public bool HasAnchorKinematics;
    public Vector3D<double> PrevAnchorWorld;
    public Vector3 PrevAnchorVel;

    // --- Stage 5C Automatic Slip &amp; Reflexive Flail-to-Catch State ---
    public ClimbSlipState SlipState;
    public float SlipStateTimer;
    public int SlippedLimbIndex;
    public float FlailDropSpeed;
    public Vector3D<double> FlailReachTargetWorld;

    public int ValidHoldCount =>
        (HandL.Valid ? 1 : 0) + (HandR.Valid ? 1 : 0) + (FootL.Valid ? 1 : 0) + (FootR.Valid ? 1 : 0);

    public int ValidProximalCount =>
        (KneeL.Valid ? 1 : 0) + (KneeR.Valid ? 1 : 0) + (ElbowL.Valid ? 1 : 0) + (ElbowR.Valid ? 1 : 0);

    public int TotalContactCount => ValidHoldCount + ValidProximalCount;
}
