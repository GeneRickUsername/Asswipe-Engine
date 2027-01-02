using System.Numerics;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>Height line of a guard or incoming melee attack (maps directly to high/mid/low guard postures).</summary>
public enum GuardLine : byte
{
    Mid = 0,
    High = 1,
    Low = 2
}

/// <summary>Multi-beat tactical plan executed by skilled melee combatants (1–2 step lookahead).</summary>
public enum TacticalSequenceKind : byte
{
    None = 0,
    /// <summary>Beat 1: throw a high probe and cancel mid-windup (feint) to pull the guard up. Beat 2: angle off and cut low/flank.</summary>
    FeintHighCutLow = 1,
    /// <summary>Beat 1: void/sidestep dynamically outside the enemy's incoming blade plane. Beat 2: step diagonally into their recovery with a counter-cut.</summary>
    AngleOffCounter = 2,
    /// <summary>Beat 1: lateral beat/cut to displace the enemy's centerline blade. Beat 2: explosive centerline thrust or heavy cleave.</summary>
    ProbeThenThrust = 3,
    /// <summary>Beat 1: close measure with tight half-sword control. Beat 2: pommel/short-lever strike into the opening.</summary>
    CloseMeasurePress = 4
}

/// <summary>
/// Live spatial and biomechanical snapshot of a melee duel: distances, relative blade geometry, opponent attack
/// phase/line, guard posture, and combatant skill (0 = novice, 0.5 = trained 1-step, 0.85+ = master 2-step).
/// </summary>
public struct CombatSpatialSnapshot
{
    public float Distance;
    public float WeaponRange;
    public float SpacingTolerance;
    public float Skill;         // 0..1 normalized tactical skill
    public float Aggression;    // 0..1 aggression
    public float Agility;       // speed scale (~0.5..2.0)
    public float Dt;

    public bool Armed;
    public bool Visible;
    public bool EnemyReeling;
    public bool InCounterWindow;
    public bool AutoDefend;
    public bool BlockedLockout;
    public bool SelfStaggered;
    public bool SelfFeinting;

    public CombatActionState SelfState;
    public float SelfPhase;      // 0..1 progress through current state
    public WeaponGripStyle SelfGrip;

    public CombatActionState EnemyState;
    public float EnemyPhase;     // 0..1 progress through enemy state
    public bool EnemyHeavy;
    public MoveDirection EnemyDirection;
    public GuardLine EnemyGuardLine;

    /// <summary>
    /// Enemy blade tip lateral offset in my body frame (+1 = to my left, -1 = to my right, 0 = centerline)
    /// and vertical height above my hips (m). Derived from live BladeGeometrySystem when armed.
    /// </summary>
    public bool HasEnemyBlade;
    public float EnemyBladeSide;
    public float EnemyBladeHeight;
    /// <summary>How quickly the enemy blade tip is closing toward me (positive = incoming threat).</summary>
    public float EnemyBladeClosing;
}

/// <summary>Lightweight runtime tactical state stored on each AI combatant (zero heap allocations).</summary>
public struct CombatTacticalPlan
{
    public TacticalSequenceKind Sequence;
    /// <summary>0 = inactive, 1 = executing Beat 1 (setup/void/feint), 2 = executing Beat 2 (exploit/punish).</summary>
    public byte Beat;
    public float PlanTimer;
    /// <summary>Preferred circling / angle-off side (+1 = circle right around enemy, -1 = circle left).</summary>
    public float CircleSign;
    public float CircleTimer;
    /// <summary>Target guard pitch smoothly interpolated by the fighter's aim direction.</summary>
    public GuardLine DesiredGuard;
    /// <summary>True while Beat 1 of a feint is winding up and waiting to cancel at the feint apex.</summary>
    public bool PendingFeintRelease;
    /// <summary>Planned Beat 2 strike direction and heavy flag prepared during Beat 1.</summary>
    public MoveDirection FollowupDirection;
    public bool FollowupHeavy;
}

/// <summary>Concrete movement, guard, grip, and strike intent emitted by <see cref="CombatTacticalPlanner"/>.</summary>
public struct CombatTacticalDecision
{
    /// <summary>Local movement override in body frame: X = strafe right(+), Y = advance forward(+).</summary>
    public Vector2 MoveOverride;
    public bool HasMoveOverride;
    public GuardLine DesiredGuard;
    public bool WantBlock;
    public bool WantAttack;
    public bool WantHeavy;
    public MoveDirection AttackDirection;
    /// <summary>True to launch a strike with HoldToStrike=true so FeintSystem can pull it back mid-windup.</summary>
    public bool HoldToStrike;
    /// <summary>Keep AttackHeld down while true; drop to false mid-windup to execute a live feint!</summary>
    public bool AttackHeld;
    /// <summary>Optional dynamic grip switch (e.g., HalfSword in tight measure, TwoHanded at standard measure).</summary>
    public WeaponGripStyle? DesiredGrip;
    /// <summary>Multiplier applied to the post-strike cooldown (e.g., 0.35x between Beat 1 and Beat 2).</summary>
    public float NextIntervalScale;
}

/// <summary>
/// Pure deterministic melee tactical planner implementing skill-scaled dynamic body/weapon awareness:
/// <list type="bullet">
/// <item><b>Skill 0.00–0.32 (Novice, 0-step)</b>: reactive guards, basic cuts, minimal lateral movement.</item>
/// <item><b>Skill 0.32–0.68 (Trained, 1-step)</b>: reads live enemy blade side/height, pre-matches High/Mid/Low guard,
/// angles off incoming swings, punishes recovery/whiffs, converts ripostes cleanly.</item>
/// <item><b>Skill 0.68–1.00 (Master, 2-step)</b>: plans 2-beat combinations (Feint High -> Cut Low, Angle-Off Void -> Flank Counter,
/// Lateral Beat -> Centerline Thrust) and adapts grip (Half-Sword vs Two-Handed) to measure.</item>
/// </list>
/// </summary>
public static class CombatTacticalPlanner
{
    public const float TrainedThreshold = 0.32f;
    public const float MasterThreshold = 0.68f;

    /// <summary>Computes normalized 0..1 tactical combat skill from school familiarity, agility, and optional YAML override.</summary>
    public static float ComputeSkill(float styleFamiliarity, float agility, float explicitSkill = -1f)
    {
        if (explicitSkill >= 0f) return Math.Clamp(explicitSkill, 0f, 1f);
        float fam = Math.Clamp(styleFamiliarity, 0f, 1f);
        float agi = Math.Clamp((agility - 0.65f) / 0.85f, 0f, 1f);
        return Math.Clamp(fam * 0.65f + agi * 0.35f, 0.05f, 1f);
    }

    /// <summary>Maps a discrete <see cref="GuardLine"/> to aim pitch radians read by ProceduralAnimationSystem.Combat.</summary>
    public static float GuardLineToPitchRad(GuardLine line) => line switch
    {
        GuardLine.High => +0.38f,
        GuardLine.Low => -0.34f,
        _ => 0f
    };

    /// <summary>Infers the vertical guard line from an aim pitch angle (radians).</summary>
    public static GuardLine PitchRadToGuardLine(float pitchRad) =>
        pitchRad > 0.20f ? GuardLine.High : (pitchRad < -0.18f ? GuardLine.Low : GuardLine.Mid);

    /// <summary>
    /// Evaluates the current spatial combat state, advances any active 1–2 step plan, and returns movement, guard,
    /// grip, feint, and attack decisions for this tick.
    /// </summary>
    public static CombatTacticalDecision Decide(
        in CombatSpatialSnapshot snap,
        ref CombatTacticalPlan plan,
        bool canAttackNow,
        float roll01,
        float roll2)
    {
        var dec = new CombatTacticalDecision
        {
            DesiredGuard = plan.DesiredGuard,
            NextIntervalScale = 1f
        };

        float skill = Math.Clamp(snap.Skill, 0f, 1f);
        bool trained = skill >= TrainedThreshold;
        bool master = skill >= MasterThreshold;
        float dt = MathF.Max(0f, snap.Dt);

        // Maintain natural dynamic circling direction (flips periodically or away from enemy's live blade side!)
        plan.CircleTimer -= dt;
        if (plan.CircleSign == 0f || plan.CircleTimer <= 0f)
        {
            plan.CircleSign = roll01 < 0.5f ? 1f : -1f;
            plan.CircleTimer = 1.1f + roll2 * 1.4f;
        }
        if (plan.PlanTimer > 0f)
        {
            plan.PlanTimer -= dt;
            if (plan.PlanTimer <= 0f)
            {
                plan.Sequence = TacticalSequenceKind.None;
                plan.Beat = 0;
                plan.PendingFeintRelease = false;
            }
        }

        // Dynamic grip adaptation for armed masters: choke up to HalfSword in tight measure, return to TwoHanded at standard range.
        if (snap.Armed && master && snap.SelfState == CombatActionState.Idle)
        {
            if (snap.Distance < snap.WeaponRange * 0.58f && snap.SelfGrip == WeaponGripStyle.TwoHanded)
                dec.DesiredGrip = WeaponGripStyle.HalfSword;
            else if (snap.Distance > snap.WeaponRange * 0.78f && snap.SelfGrip == WeaponGripStyle.HalfSword)
                dec.DesiredGrip = WeaponGripStyle.TwoHanded;
        }

        // Predict enemy's incoming attack line from live blade geometry + direction.
        bool enemyThreatening = snap.Visible
            && snap.Distance < MathF.Max(2.5f, snap.WeaponRange + 0.85f)
            && snap.EnemyState is CombatActionState.Windup or CombatActionState.Active;
        bool enemyRecovering = snap.Visible && (snap.EnemyState == CombatActionState.Recovery || snap.EnemyState == CombatActionState.Staggered || snap.EnemyReeling);

        GuardLine predictedThreatLine = PredictIncomingLine(in snap);
        // Side to step AWAY from enemy blade (in my body frame: +X = right, -X = left; EnemyBladeSide +1 = to my left -> step right +1!)
        float awayFromBladeX = snap.HasEnemyBlade && MathF.Abs(snap.EnemyBladeSide) > 0.08f
            ? (snap.EnemyBladeSide > 0f ? +1f : -1f)
            : plan.CircleSign;

        // -----------------------------------------------------------------------------------------
        // 1. Live Feint Execution (Beat 1 -> Beat 2 hand-off for Master 2-step feint sequences)
        // -----------------------------------------------------------------------------------------
        if (plan.PendingFeintRelease)
        {
            if (snap.SelfState == CombatActionState.Windup)
            {
                // Keep AttackHeld true until ~62% of windup (enough to visibly threaten and pull enemy guard!),
                // then drop AttackHeld to false so FeintSystem snaps back into Recovery and Beat 2 fires immediately!
                if (snap.SelfPhase < 0.60f)
                {
                    dec.AttackHeld = true;
                    dec.HasMoveOverride = true;
                    dec.MoveOverride = new Vector2(awayFromBladeX * 0.45f, 0.20f);
                    dec.DesiredGuard = GuardLine.High;
                    return dec;
                }
                else
                {
                    dec.AttackHeld = false;
                    plan.PendingFeintRelease = false;
                    plan.Beat = 2;
                    plan.PlanTimer = 0.85f;
                    // Angle off laterally right as the feint cancels!
                    dec.HasMoveOverride = true;
                    dec.MoveOverride = new Vector2(awayFromBladeX * 0.85f, 0.35f);
                    dec.DesiredGuard = GuardLine.Low;
                    return dec;
                }
            }
            else if (snap.SelfState != CombatActionState.Idle)
            {
                plan.PendingFeintRelease = false;
            }
        }

        // -----------------------------------------------------------------------------------------
        // 2. Dynamic Guard Matching & Angle-Off Voiding against an incoming strike (1-step & 2-step)
        // -----------------------------------------------------------------------------------------
        if (enemyThreatening)
        {
            if (trained)
            {
                // Pre-match guard height line BEFORE the strike arrives!
                dec.DesiredGuard = predictedThreatLine;
                plan.DesiredGuard = predictedThreatLine;

                // Dynamic lateral void / angle-off footwork: move perpendicular out of the swing plane instead of standing still!
                float voidStrafe = awayFromBladeX * (snap.EnemyHeavy ? 0.92f : 0.68f);
                float voidBack = snap.Distance < snap.WeaponRange * 0.72f ? -0.45f : -0.18f;
                dec.HasMoveOverride = true;
                dec.MoveOverride = new Vector2(voidStrafe, voidBack);

                // Master (2-step): prepare Beat 2 flank counter right as we void their heavy/windup swing!
                if (master && plan.Sequence == TacticalSequenceKind.None && snap.EnemyState == CombatActionState.Windup)
                {
                    plan.Sequence = TacticalSequenceKind.AngleOffCounter;
                    plan.Beat = 1;
                    plan.PlanTimer = 1.25f;
                    plan.FollowupDirection = awayFromBladeX > 0f ? MoveDirection.Right : MoveDirection.Left;
                    plan.FollowupHeavy = snap.EnemyHeavy || roll2 < 0.45f;
                }
            }

            if (!snap.AutoDefend)
                dec.WantBlock = true;
            return dec;
        }

        // -----------------------------------------------------------------------------------------
        // 3. Immediate Riposte after a parry/bind (Trained & Master)
        // -----------------------------------------------------------------------------------------
        if (snap.InCounterWindow && snap.SelfState is CombatActionState.Idle or CombatActionState.Recovery && !snap.SelfStaggered)
        {
            float riposteChance = trained ? (master ? 0.95f : 0.72f) : 0.25f;
            if (roll01 < riposteChance)
            {
                dec.WantAttack = true;
                dec.WantHeavy = master && roll2 < 0.45f;
                dec.AttackDirection = snap.EnemyGuardLine == GuardLine.High ? MoveDirection.Forward : MoveDirection.Neutral;
                dec.DesiredGuard = GuardLine.Mid;
                dec.HasMoveOverride = true;
                dec.MoveOverride = new Vector2(awayFromBladeX * 0.35f, 0.55f);
                dec.NextIntervalScale = 0.55f;
                return dec;
            }
        }

        // -----------------------------------------------------------------------------------------
        // 4. Execute Beat 2 of an active 2-step sequence (Exploit the opening we just created!)
        // -----------------------------------------------------------------------------------------
        if (plan.Sequence != TacticalSequenceKind.None && plan.Beat == 2 && !snap.BlockedLockout && !snap.SelfStaggered)
        {
            bool readyForBeat2 = snap.SelfState is CombatActionState.Idle or CombatActionState.Recovery;
            if (readyForBeat2 && snap.Distance <= snap.WeaponRange + 0.45f)
            {
                dec.WantAttack = true;
                dec.WantHeavy = plan.FollowupHeavy;
                dec.AttackDirection = plan.FollowupDirection;
                dec.DesiredGuard = plan.Sequence == TacticalSequenceKind.FeintHighCutLow ? GuardLine.Low : GuardLine.Mid;
                dec.HasMoveOverride = true;
                dec.MoveOverride = new Vector2(awayFromBladeX * 0.55f, 0.65f);
                dec.NextIntervalScale = 0.75f;
                plan.Sequence = TacticalSequenceKind.None;
                plan.Beat = 0;
                return dec;
            }
        }

        // Transition AngleOffCounter Beat 1 -> Beat 2 as soon as enemy whiffs into Recovery!
        if (plan.Sequence == TacticalSequenceKind.AngleOffCounter && plan.Beat == 1 && enemyRecovering)
        {
            plan.Beat = 2;
            plan.PlanTimer = 0.75f;
        }
        // Transition ProbeThenThrust Beat 1 -> Beat 2 as soon as our probe reaches Recovery/Idle!
        if (plan.Sequence == TacticalSequenceKind.ProbeThenThrust && plan.Beat == 1 && snap.SelfState == CombatActionState.Recovery)
        {
            plan.Beat = 2;
            plan.PlanTimer = 0.75f;
        }

        // -----------------------------------------------------------------------------------------
        // 5. Dynamic Neutral Measure Footwork & Opening Guard Selection (Never stand robotic!)
        // -----------------------------------------------------------------------------------------
        if (trained && snap.Visible)
        {
            // Hold a live counter-guard offset from enemy's guard to threaten their open line
            dec.DesiredGuard = snap.EnemyGuardLine switch
            {
                GuardLine.High => GuardLine.Mid,
                GuardLine.Low => GuardLine.High,
                _ => plan.CircleSign > 0f ? GuardLine.High : GuardLine.Mid
            };
            plan.DesiredGuard = dec.DesiredGuard;

            // Smooth dynamic circling + measure control around optimal weapon range
            float desiredDist = snap.SpacingTolerance >= 0f ? snap.WeaponRange : snap.WeaponRange * 0.88f;
            float distErr = snap.Distance - desiredDist;
            float fwd = Math.Clamp(distErr * 1.4f, -0.65f, 0.75f);
            float strafe = plan.CircleSign * (master ? 0.58f : 0.38f);
            if (enemyRecovering)
            {
                // Step sharply INTO range to punish an enemy recovery!
                fwd = 0.82f;
                strafe = awayFromBladeX * 0.42f;
            }
            dec.HasMoveOverride = true;
            dec.MoveOverride = new Vector2(strafe, fwd);
        }

        // -----------------------------------------------------------------------------------------
        // 6. Attack / 2-Step Sequence Initiation
        // -----------------------------------------------------------------------------------------
        bool punishWindow = trained && enemyRecovering && snap.Distance <= snap.WeaponRange + 0.35f;
        if ((!canAttackNow && !punishWindow) || snap.BlockedLockout || snap.SelfStaggered)
            return dec;

        if (snap.SpacingTolerance >= 0f && snap.Distance < snap.WeaponRange - snap.SpacingTolerance - 0.12f && !punishWindow)
            return dec;

        // 1-step recovery punish (Trained & Master)
        if (punishWindow)
        {
            dec.WantAttack = true;
            dec.WantHeavy = master || roll01 < 0.45f;
            dec.AttackDirection = PickExploitDirection(in snap, awayFromBladeX, roll2);
            dec.NextIntervalScale = 0.65f;
            return dec;
        }

        // 2-step sequence planning (Master)
        if (master && snap.Armed && plan.Sequence == TacticalSequenceKind.None && snap.SelfState == CombatActionState.Idle)
        {
            if (roll01 < 0.34f)
            {
                // Plan 1: Feint High -> Cut Low/Flank!
                plan.Sequence = TacticalSequenceKind.FeintHighCutLow;
                plan.Beat = 1;
                plan.PlanTimer = 1.25f;
                plan.PendingFeintRelease = true;
                plan.FollowupDirection = awayFromBladeX > 0f ? MoveDirection.Right : MoveDirection.Left;
                plan.FollowupHeavy = roll2 < 0.55f;

                dec.WantAttack = true;
                dec.HoldToStrike = true;
                dec.AttackHeld = true;
                dec.AttackDirection = MoveDirection.Neutral; // High overhead chop probe
                dec.DesiredGuard = GuardLine.High;
                dec.NextIntervalScale = 0.25f;
                return dec;
            }
            if (roll01 < 0.62f)
            {
                // Plan 2: Lateral Beat/Cut -> Centerline Thrust!
                plan.Sequence = TacticalSequenceKind.ProbeThenThrust;
                plan.Beat = 1;
                plan.PlanTimer = 1.35f;
                plan.FollowupDirection = MoveDirection.Forward; // Stich / Tsuki centerline thrust!
                plan.FollowupHeavy = roll2 < 0.35f;

                dec.WantAttack = true;
                dec.AttackDirection = plan.CircleSign > 0f ? MoveDirection.Left : MoveDirection.Right;
                dec.DesiredGuard = GuardLine.Mid;
                dec.NextIntervalScale = 0.35f;
                return dec;
            }
        }

        // Standard varied attack selection (uses all 5 directions + heavy attacks scaled by skill!)
        dec.WantAttack = true;
        if (trained)
        {
            dec.AttackDirection = PickExploitDirection(in snap, awayFromBladeX, roll01);
            dec.WantHeavy = roll2 < (0.22f + 0.20f * snap.Aggression);
        }
        else
        {
            // Novice: simple predictable cuts
            dec.AttackDirection = roll01 < 0.55f ? MoveDirection.Neutral
                : (roll01 < 0.80f ? (roll2 < 0.5f ? MoveDirection.Left : MoveDirection.Right) : MoveDirection.Forward);
            dec.WantHeavy = roll2 < 0.12f;
        }

        return dec;
    }

    private static GuardLine PredictIncomingLine(in CombatSpatialSnapshot snap)
    {
        if (snap.HasEnemyBlade)
        {
            if (snap.EnemyBladeHeight > 0.52f) return GuardLine.High;
            if (snap.EnemyBladeHeight < -0.05f) return GuardLine.Low;
        }
        return snap.EnemyDirection switch
        {
            MoveDirection.Neutral => GuardLine.High,
            MoveDirection.Back => GuardLine.Low,
            _ => GuardLine.Mid
        };
    }

    private static MoveDirection PickExploitDirection(in CombatSpatialSnapshot snap, float openSideX, float roll)
    {
        // Target the open line opposite the enemy's current guard or live blade side!
        if (snap.EnemyGuardLine == GuardLine.High)
            return roll < 0.55f ? MoveDirection.Forward : MoveDirection.Back; // Thrust or rising under-cut under high guard
        if (snap.EnemyGuardLine == GuardLine.Low)
            return roll < 0.55f ? MoveDirection.Neutral : (openSideX > 0f ? MoveDirection.Right : MoveDirection.Left);
        if (snap.HasEnemyBlade && MathF.Abs(snap.EnemyBladeSide) > 0.15f)
            return openSideX > 0f ? MoveDirection.Right : MoveDirection.Left;
        return roll switch
        {
            < 0.25f => MoveDirection.Forward,
            < 0.50f => MoveDirection.Right,
            < 0.75f => MoveDirection.Left,
            < 0.90f => MoveDirection.Neutral,
            _ => MoveDirection.Back
        };
    }
}
