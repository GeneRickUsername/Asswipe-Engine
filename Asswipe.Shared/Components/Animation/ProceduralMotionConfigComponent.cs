using Asswipe.Shared.Components;

namespace Asswipe.Shared.Components.Animation;

/// <summary>
/// Live-tunable biomechanical parameters for all procedural movement &amp; animation stages (Gait, Crouch, Crawl,
/// Parkour Dive-Leap -> Hand-Catch -> Shoulder/Feet Roll, and Gymnast Hand-Push Leap Exit).
/// Editable in real time inside the Procedural Motion Editor and automatically read by
/// <see cref="Asswipe.Shared.Animation.ParametricGaitModel"/>,
/// <see cref="Asswipe.Shared.Animation.ParametricRollModel"/>, and
/// <see cref="Asswipe.Shared.Movement.MovementManeuvers"/>.
/// </summary>
public struct ProceduralMotionConfigComponent : IComponent
{
    // --- Gait & Crouch ---
    public float CrouchDropY;
    public float CrouchBackZ;
    public float CrouchSpinePitchDeg;
    public float CrouchChestPitchDeg;
    public float CrouchHeadForwardZ;
    public float CrouchHipRiseDeg;
    public float CrouchHipYawDeg;
    public float WalkBounceAmp;
    public float RunBounceAmp;
    public float ArmSwingWalkDeg;
    public float ArmSwingRunDeg;
    public float ArmElbowRunDeg;
    /// <summary>Speed-smoothing spring frequency (Hz) for walk/jog/run responsiveness.</summary>
    public float GaitSpeedResponseHz;

    // --- Parkour Dive-Leap -> Hand-Catch -> Shoulder/Feet Roll (Puddle & Maulder 2013; Lawson 2015) ---
    /// <summary>Speed (m/s) where the walk-drive launches into the forward dive-leap.</summary>
    public float DiveLeapMinSpeed;
    /// <summary>Max walk-drive gather time (s) before leaping if starting from a slow walk.</summary>
    public float WalkDriveMaxTime;
    /// <summary>Airborne + push-off duration (s) of the dive-leap before hands catch the floor.</summary>
    public float DiveLeapDuration;
    /// <summary>Fraction (0.15..0.55) of DiveLeap where feet stay locked to the ground extending legs before toe-off.</summary>
    public float DivePushOffFraction;
    /// <summary>Parabolic CoM lift (m) during the dive-leap (scaled higher at low speed, flatter at high speed).</summary>
    public float DiveLeapHeight;
    /// <summary>Forward dive pitch (deg) of the torso at hand-catch touchdown (flatter/steeper with speed).</summary>
    public float DiveLeapPitchDeg;
    /// <summary>Horizontal speed multiplier on dive-leap push-off.</summary>
    public float DiveLeapSpeedBoost;
    /// <summary>How strongly approach speed tilts dive-leap and hand-push between steep UP (low speed) and long FORWARD (high speed).</summary>
    public float SpeedAngleStrength;

    /// <summary>Eccentric hand-catch &amp; arm-cushion duration (s) redirecting linear travel into the shoulder roll.</summary>
    public float HandCatchDuration;
    /// <summary>Peak eccentric elbow flexion (deg) during hand-catch impact absorption.</summary>
    public float CatchElbowFlexDeg;

    /// <summary>Rolling CoM height (m) during tucked shoulder/feet roll.</summary>
    public float RollComHeight;
    /// <summary>Diagonal parkour scapula-to-hip roll lead yaw (deg) protecting the spine.</summary>
    public float RollDiagonalYawDeg;
    /// <summary>Chin-to-chest head tuck pitch (deg) during catch &amp; roll.</summary>
    public float RollHeadTuckPitchDeg;
    /// <summary>Off-axis safe head turn yaw (deg) keeping the crown clear of the floor.</summary>
    public float RollHeadSafeYawDeg;
    /// <summary>Live directional steering rate (rad/s) while holding Ctrl in a roll.</summary>
    public float RollSteerRate;

    // --- Gymnast Hand-Push Block & Flight Exit (Takei / Yeadon / Knoll handspring block) ---
    /// <summary>Brief blocking repulsion contact duration (s, literature: 0.12-0.18 s) on the floor.</summary>
    public float HandPushBlockDuration;
    /// <summary>Post-block airborne parabolic flight duration (s) rotating cleanly upright onto both feet.</summary>
    public float HandPushFlightDuration;
    /// <summary>Peak CoM lift (m) of the gymnast hand-push airborne arc.</summary>
    public float HandPushJumpHeight;
    /// <summary>Forward speed multiplier during the gymnast hand-push launch.</summary>
    public float HandPushForwardBoost;

    // --- Whole-Body Righting & Crawl Transitions (VanSant 1988; Richter & VanSant 1989) ---
    /// <summary>Duration (s) of whole-body Prone -> Elbow/Hand Press -> Quadruped -> Half-Kneeling -> Stand rise.</summary>
    public float RightingProneDuration;
    /// <summary>Duration (s) of whole-body Supine -> Asymmetric Elbow Roll -> Half-Sit -> Half-Kneeling -> Stand rise.</summary>
    public float RightingSupineDuration;
    /// <summary>Duration (s) of controlled Stand/Crouch -> Half-Kneeling -> Hands/Elbows drop into Crawl.</summary>
    public float CrawlDropDuration;
    /// <summary>Duration (s) of ground shoulder/elbow/knee roll-over between Front Crawl and Back Crawl.</summary>
    public float CrawlFlipDuration;
    /// <summary>Grounded turning rate (deg/s) while crawling (replaces upright 720 deg/s spin).</summary>
    public float CrawlTurnRateDeg;
    /// <summary>PosturePhase (0..1) where lead foot locks in half-kneeling and player movement input begins steering out.</summary>
    public float RightingSteerPhase;

    // --- MGSV Responsive Locomotion, Braking Slide, 180° Pivot & Dolphin Dive ---
    /// <summary>Immediate intent-driven ground acceleration (m/s^2, replacing Overgrowth lean-gated lag).</summary>
    public float MgsvAccel;
    /// <summary>Crisp grounded deceleration (m/s^2).</summary>
    public float MgsvDecel;
    /// <summary>Tactical crouch-run speed (m/s) when sprinting while crouched.</summary>
    public float CrouchRunSpeed;
    /// <summary>Minimum speed (m/s) to trigger a lead-leg braking slide on hard stop or 180° reversal.</summary>
    public float BrakeSlideMinSpeed;
    /// <summary>Kinetic sliding friction (m/s^2) during a braking slide / 180° plant-and-cut.</summary>
    public float BrakeSlideFriction;
    /// <summary>Minimum angle (deg) between travel velocity and wish input to trigger a 180° plant-and-cut pivot.</summary>
    public float PivotReversalDeg;
    /// <summary>Horizontal launch speed (m/s) of the MGSV Dolphin Dive to prone.</summary>
    public float DolphinDiveSpeed;
    /// <summary>Total duration (s) of MGSV Dolphin Dive (push-off -> horizontal flight -> forearm/chest slide into prone).</summary>
    public float DolphinDiveDuration;
    /// <summary>Quintic pose inertialization decay window (s) on sudden state interrupts (GDC 2018 Bollo).</summary>
    public float InertializeDuration;
    /// <summary>MGSV:TPP front-loaded exponential snap-turn rate (/s) for hard &gt;105° reversals at idle/walk/crouch (lower ~7.5 for Ground Zeroes feel).</summary>
    public float HardTurnSnapRate;
    /// <summary>Angular turn rate threshold (rad/s) before MGSV centrifugal lean-turning engages (TPP keeps wide turns neutral).</summary>
    public float LeanTurnMinCurvature;
    /// <summary>Maximum speed drop fraction (0..0.55) during tight-circle MGSV centrifugal lean-turning.</summary>
    public float LeanTurnSpeedDrop;
    /// <summary>Bleed-off rate (/s) for MGSV lean-turning to recover back to neutral when straightening out.</summary>
    public float LeanTurnBleedRate;

    // --- Stage 4: Biomechanical Jumping (Bobbert 1988 CMJ; Lees & Graham-Smith 1994/2005 Long Jump) ---
    /// <summary>Standing countermovement &amp; triple-extension takeoff time (s); tightens automatically when running.</summary>
    public float JumpTakeoffDuration;
    /// <summary>Countermovement pelvis dip (m) during standing vertical jump gather.</summary>
    public float JumpGatherDropY;
    /// <summary>Upward arm-swing elevation (deg) during takeoff thrust &amp; ascent (Lees et al. 2004).</summary>
    public float JumpArmSwingDeg;
    /// <summary>Forward/upward lead-knee drive lift (m) during running long-jump takeoff &amp; ascent.</summary>
    public float JumpRunKneeDrive;
    /// <summary>Ground-locked eccentric shock-absorption landing window (s).</summary>
    public float JumpLandingDuration;
    /// <summary>Coyote-time ledge grace window (s) for responsive jumps.</summary>
    public float JumpCoyoteTime;

    // --- Stage 5A: Contextual Parkour Vaults, Wall-Run & Tic-Tac ---
    /// <summary>Horizontal speed retention multiplier coming out of a clean Speed/Kong/Dash vault.</summary>
    public float VaultSpeedRetention;
    /// <summary>Minimum obstacle height (m) considered vaultable.</summary>
    public float VaultMinHeight;
    /// <summary>Maximum obstacle height (m) considered vaultable.</summary>
    public float VaultMaxHeight;
    /// <summary>Body bank angle (deg) leaning away from wall during horizontal wall runs.</summary>
    public float WallRunBankDeg;
    /// <summary>0..1 blend weight for trailing the wall-side hand along the wall during horizontal wall runs.</summary>
    public float WallRunTrailHandWeight;
    /// <summary>Crisp elastic foot-plant kick duration (s) for a Tic-Tac wall kick-off.</summary>
    public float TicTacDuration;
    /// <summary>Outward wall kick-off speed (m/s) on a Tic-Tac or AC Side/Back Eject.</summary>
    public float TicTacKickOut;
    /// <summary>Upward lift speed (m/s) on a Tic-Tac or AC Side/Back Eject.</summary>
    public float TicTacKickUp;

    public ProceduralMotionConfigComponent()
    {
        CrouchDropY = 0.43f;
        CrouchBackZ = 0.15f;
        CrouchSpinePitchDeg = 34.0f;
        CrouchChestPitchDeg = 24.0f;
        CrouchHeadForwardZ = 0.28f;
        CrouchHipRiseDeg = 11.5f;
        CrouchHipYawDeg = 11.5f;
        WalkBounceAmp = 0.022f;
        RunBounceAmp = 0.034f;
        ArmSwingWalkDeg = 22.0f;
        ArmSwingRunDeg = 48.0f;
        ArmElbowRunDeg = 88.0f;
        GaitSpeedResponseHz = 5.0f;

        DiveLeapMinSpeed = 2.6f;
        WalkDriveMaxTime = 0.20f;
        DiveLeapDuration = 0.30f;
        DivePushOffFraction = 0.34f;
        DiveLeapHeight = 0.26f;
        DiveLeapPitchDeg = 60.0f;
        DiveLeapSpeedBoost = 1.16f;
        SpeedAngleStrength = 1.0f;

        HandCatchDuration = 0.16f;
        CatchElbowFlexDeg = 96.0f;

        RollComHeight = 0.42f;
        RollDiagonalYawDeg = 18.0f;
        RollHeadTuckPitchDeg = 48.0f;
        RollHeadSafeYawDeg = 38.0f;
        RollSteerRate = 4.5f;

        HandPushBlockDuration = 0.14f;
        HandPushFlightDuration = 0.38f;
        HandPushJumpHeight = 0.46f;
        HandPushForwardBoost = 1.15f;

        RightingProneDuration = 0.78f;
        RightingSupineDuration = 0.92f;
        CrawlDropDuration = 0.62f;
        CrawlFlipDuration = 0.56f;
        CrawlTurnRateDeg = 145.0f;
        RightingSteerPhase = 0.66f;

        MgsvAccel = 16.5f;
        MgsvDecel = 15.0f;
        CrouchRunSpeed = 3.85f;
        BrakeSlideMinSpeed = 3.1f;
        BrakeSlideFriction = 15.5f;
        PivotReversalDeg = 115.0f;
        DolphinDiveSpeed = 5.8f;
        DolphinDiveDuration = 0.62f;
        InertializeDuration = 0.13f;
        HardTurnSnapRate = 18.0f;
        LeanTurnMinCurvature = 1.9f;
        LeanTurnSpeedDrop = 0.32f;
        LeanTurnBleedRate = 7.5f;

        JumpTakeoffDuration = 0.11f;
        JumpGatherDropY = 0.22f;
        JumpArmSwingDeg = 115.0f;
        JumpRunKneeDrive = 0.36f;
        JumpLandingDuration = 0.22f;
        JumpCoyoteTime = 0.11f;

        VaultSpeedRetention = 0.94f;
        VaultMinHeight = 0.42f;
        VaultMaxHeight = 1.35f;
        WallRunBankDeg = 28.0f;
        WallRunTrailHandWeight = 0.85f;
        TicTacDuration = 0.14f;
        TicTacKickOut = 5.4f;
        TicTacKickUp = 5.8f;
    }

    public static ProceduralMotionConfigComponent Default => new();
}
