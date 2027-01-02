using System.Numerics;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>
/// Headless unit tests for character-space arm/torso collision avoidance (<see cref="TorsoAvoidance"/>)
/// and skill-scaled 1–2 step dynamic sword combat AI (<see cref="CombatTacticalPlanner"/>).
/// </summary>
public sealed class CombatTacticsAndAvoidanceTests
{
    [Fact]
    public void TwoBoneTorsoAvoidance_ClearsCrossBodyRibcagePenetration()
    {
        Span<TorsoCapsule> caps = stackalloc TorsoCapsule[3];
        int n = TorsoAvoidance.BuildTorsoCapsules(
            hips: new Vector3(0f, 0.96f, 0f),
            spine: new Vector3(0f, 1.12f, 0f),
            chest: new Vector3(0f, 1.32f, 0f),
            neck: new Vector3(0f, 1.48f, 0f),
            head: new Vector3(0f, 1.62f, 0f),
            shoulderHalfWidth: 0.20f,
            dest: caps);
        Assert.Equal(3, n);

        // Right shoulder (-0.20, 1.42, 0) reaching aggressively across the chest to (+0.18, 1.24, 0.08)
        Vector3 shoulder = new(-0.20f, 1.42f, 0f);
        Vector3 crossTarget = new(+0.18f, 1.24f, 0.08f);
        Vector3 pole = Vector3.Normalize(new Vector3(-0.74f, -0.54f, 0.20f));

        bool ok = TorsoAvoidance.SolveTwoBoneAvoidingTorso(
            shoulder, 0.30f, 0.28f, crossTarget, pole, caps[..n], TorsoAvoidance.DefaultArmRadius, pinHand: false,
            out Vector3 elbow, out Vector3 wrist, out _);

        Assert.True(ok);
        float pen = TorsoAvoidance.MeasureArmPenetration(shoulder, elbow, wrist, TorsoAvoidance.DefaultArmRadius, caps[..n], out _);
        Assert.True(pen < 0.01f, $"Expected forearm/elbow to clear torso capsules, got penetration {pen:F4} m.");
        Assert.True(wrist.Z > crossTarget.Z, $"Expected cross-body hand to push forward (+Z) from {crossTarget.Z:F3}, got Z={wrist.Z:F3}.");
    }

    [Fact]
    public void BlendAroundTorso_SweepsAroundFrontInsteadOfChordingThroughChest()
    {
        Vector3 rightGuard = new(-0.30f, 1.20f, 0.20f);
        Vector3 leftFollowThrough = new(+0.32f, 1.18f, 0.20f);
        Vector3 center = new(0f, 0f, 0.04f);
        float minR = 0.30f;

        Vector3 mid = TorsoAvoidance.BlendAroundTorso(rightGuard, leftFollowThrough, 0.5f, center, minR);
        float midRad = new Vector2(mid.X - center.X, mid.Z - center.Z).Length();
        Assert.True(mid.Z > 0.28f, $"Midpoint should arc out in front of chest, got Z={mid.Z:F3}.");
        Assert.True(midRad >= minR - 1e-3f, $"Midpoint radial distance {midRad:F3} dipped inside torso clearance {minR:F3}.");
    }

    [Fact]
    public void TacticalPlanner_TrainedAnticipatesHighStrikeAndAnglesOff()
    {
        var plan = new CombatTacticalPlan();
        var snap = new CombatSpatialSnapshot
        {
            Distance = 1.65f,
            WeaponRange = 1.70f,
            SpacingTolerance = 0.1f,
            Skill = 0.52f, // Trained (1-step)
            Aggression = 0.5f,
            Agility = 1.0f,
            Dt = 0.016f,
            Armed = true,
            Visible = true,
            EnemyState = CombatActionState.Windup,
            EnemyHeavy = true,
            EnemyDirection = MoveDirection.Neutral,
            HasEnemyBlade = true,
            EnemyBladeSide = +0.65f, // Enemy blade is on my left -> should angle off to my right (+X)
            EnemyBladeHeight = +0.72f, // High overhead windup -> should raise High guard
        };

        var dec = CombatTacticalPlanner.Decide(in snap, ref plan, canAttackNow: true, roll01: 0.4f, roll2: 0.5f);
        Assert.Equal(GuardLine.High, dec.DesiredGuard);
        Assert.True(dec.HasMoveOverride);
        Assert.True(dec.MoveOverride.X > 0.5f, $"Expected Trained fighter to angle off right (+X) away from left-side blade, got X={dec.MoveOverride.X:F2}.");
        Assert.Equal(TacticalSequenceKind.None, plan.Sequence);
    }

    [Fact]
    public void TacticalPlanner_MasterPlansTwoStepFeintAndExecutesSecondBeat()
    {
        var plan = new CombatTacticalPlan();
        var neutralSnap = new CombatSpatialSnapshot
        {
            Distance = 1.60f,
            WeaponRange = 1.70f,
            SpacingTolerance = 0.1f,
            Skill = 0.90f, // Master (2-step)
            Aggression = 0.6f,
            Agility = 1.2f,
            Dt = 0.016f,
            Armed = true,
            Visible = true,
            SelfState = CombatActionState.Idle,
            SelfGrip = WeaponGripStyle.TwoHanded,
            EnemyState = CombatActionState.Idle,
            EnemyGuardLine = GuardLine.Mid,
        };

        // Beat 1: initiate FeintHighCutLow
        var beat1 = CombatTacticalPlanner.Decide(in neutralSnap, ref plan, canAttackNow: true, roll01: 0.15f, roll2: 0.40f);
        Assert.Equal(TacticalSequenceKind.FeintHighCutLow, plan.Sequence);
        Assert.Equal(1, plan.Beat);
        Assert.True(beat1.WantAttack && beat1.HoldToStrike && beat1.AttackHeld);

        // Mid-windup apex: drop AttackHeld so FeintSystem cancels into Recovery and advances to Beat 2!
        var apexSnap = neutralSnap;
        apexSnap.SelfState = CombatActionState.Windup;
        apexSnap.SelfPhase = 0.65f;
        var cancel = CombatTacticalPlanner.Decide(in apexSnap, ref plan, canAttackNow: false, roll01: 0.5f, roll2: 0.5f);
        Assert.False(cancel.AttackHeld);
        Assert.Equal(2, plan.Beat);

        // Beat 2: fire follow-up flank cut immediately on recovery!
        var recSnap = neutralSnap;
        recSnap.SelfState = CombatActionState.Recovery;
        var beat2 = CombatTacticalPlanner.Decide(in recSnap, ref plan, canAttackNow: false, roll01: 0.5f, roll2: 0.5f);
        Assert.True(beat2.WantAttack, "Master should execute Beat 2 follow-up strike immediately after feint cancel.");
        Assert.Equal(GuardLine.Low, beat2.DesiredGuard);
        Assert.Equal(TacticalSequenceKind.None, plan.Sequence);
    }

    [Fact]
    public void TacticalPlanner_MasterSwitchesToHalfSwordInTightMeasure()
    {
        var plan = new CombatTacticalPlan();
        var tightSnap = new CombatSpatialSnapshot
        {
            Distance = 0.85f,
            WeaponRange = 1.75f,
            SpacingTolerance = 0.1f,
            Skill = 0.88f,
            Armed = true,
            Visible = true,
            SelfState = CombatActionState.Idle,
            SelfGrip = WeaponGripStyle.TwoHanded,
            Dt = 0.016f,
        };

        var dec = CombatTacticalPlanner.Decide(in tightSnap, ref plan, canAttackNow: false, roll01: 0.5f, roll2: 0.5f);
        Assert.Equal(WeaponGripStyle.HalfSword, dec.DesiredGrip);
    }
}
