using System.Numerics;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Movement;
using Asswipe.Shared.Systems.Movement;
using Xunit;

namespace Asswipe.ServerTests;

public class ParametricLocomotionAndCrawlTests
{
    [Fact]
    public void Standing_HasRelaxedArmsSoftKneesAndSubtleBreathingSway()
    {
        var a = ParametricGaitModel.Evaluate(new ParametricGaitInput
        {
            Speed = 0f, WalkSpeed = 2.2f, RunSpeed = 5.5f,
            Phase = 0f, StrideAmount = 0f, Crouch = 0f, GaitWeight = 1f, Time = 0f
        });
        var b = ParametricGaitModel.Evaluate(new ParametricGaitInput
        {
            Speed = 0f, WalkSpeed = 2.2f, RunSpeed = 5.5f,
            Phase = 0f, StrideAmount = 0f, Crouch = 0f, GaitWeight = 1f, Time = 1.0f
        });

        // Soft tactical bent knees at ready standing (~7.2 cm athletic drop, MGSV idle GIF)
        Assert.InRange(a.PelvisDropY, -0.090f, -0.045f);
        // Combat-ready relaxed arms (~26-34 deg soft elbow bend, hanging downward)
        Assert.True(a.LeftArm.UpperDir.Y < -0.90f);
        Assert.True(a.RightArm.UpperDir.Y < -0.90f);
        Assert.InRange(a.LeftArm.ElbowFlexRad * (180f / MathF.PI), 24f, 34f);
        // Subtle postural breathing variation over time without drifting pelvis off travel line (< 3 mm!)
        Assert.True(MathF.Abs(a.PelvisLateralX) < 0.003f);
        Assert.True(MathF.Abs(b.PelvisLateralX) < 0.003f);
        Assert.True(MathF.Abs(a.ChestPitch - b.ChestPitch) > 1e-4f);
    }

    [Fact]
    public void Walk_Jog_Run_ScaleElbowFlexionStrideAndForwardLeanMonotonically()
    {
        var walk = ParametricGaitModel.Evaluate(new ParametricGaitInput
        {
            Speed = 1.8f, WalkSpeed = 2.2f, RunSpeed = 5.5f,
            Phase = 0.0f, StrideAmount = 1f, Crouch = 0f, GaitWeight = 1f
        });
        var jog = ParametricGaitModel.Evaluate(new ParametricGaitInput
        {
            Speed = 3.7f, WalkSpeed = 2.2f, RunSpeed = 5.5f,
            Phase = 0.0f, StrideAmount = 1f, Crouch = 0f, GaitWeight = 1f
        });
        var run = ParametricGaitModel.Evaluate(new ParametricGaitInput
        {
            Speed = 5.5f, WalkSpeed = 2.2f, RunSpeed = 5.5f,
            Phase = 0.0f, StrideAmount = 1f, Crouch = 0f, GaitWeight = 1f
        });

        // Stride scale increases Walk < Jog < Run
        Assert.True(walk.StrideScale < jog.StrideScale && jog.StrideScale < run.StrideScale);

        // Forward torso pitch increases Walk < Jog < Run
        float walkLean = walk.SpinePitch + walk.ChestPitch;
        float jogLean = jog.SpinePitch + jog.ChestPitch;
        float runLean = run.SpinePitch + run.ChestPitch;
        Assert.True(walkLean < jogLean && jogLean < runLean);

        // Elbow flexion matched to MGSV GIFs: relaxed tactical walk (~16-30°), rhythmic jog (~80-98°), explosive sprint (~74-108°)
        float walkElbowDeg = walk.RightArm.ElbowFlexRad * (180f / MathF.PI);
        float jogElbowDeg = jog.RightArm.ElbowFlexRad * (180f / MathF.PI);
        float runElbowDeg = run.RightArm.ElbowFlexRad * (180f / MathF.PI);
        Assert.InRange(walkElbowDeg, 14f, 34f);
        Assert.InRange(jogElbowDeg, 70f, 102f);
        Assert.InRange(runElbowDeg, 66f, 114f);
        Assert.True(run.RightArm.ForearmDir.Y < 0.72f); // Forearm reaches cheek/shoulder peak, never skyward
        Assert.True(run.RightArm.UpperDir.Y < -0.50f);  // Energetic sprint drive without flailing overhead

        // Straight hip-knee-foot line during walk/jog/run (zero outward bow-legged splay!)
        Assert.Equal(0f, walk.KneeSplayOut);
        Assert.Equal(0f, walk.StanceWidthAdd);
        Assert.Equal(0f, run.KneeSplayOut);

        // Contralateral sprint arm sync at peak high-knee split (phase 0.28 = Right high-knee forward / Left rear push-off):
        // Left arm MUST drive forward across chest while Right arm drives far back behind the hip (100% contralateral)!
        var runSplit = ParametricGaitModel.Evaluate(new ParametricGaitInput
        {
            Speed = 5.5f, WalkSpeed = 2.2f, RunSpeed = 5.5f,
            Phase = 0.28f, StrideAmount = 1f, Crouch = 0f, GaitWeight = 1f
        });
        Assert.True(runSplit.LeftArm.UpperDir.Z > 0.14f);
        Assert.True(runSplit.RightArm.UpperDir.Z < -0.60f);

        // Thoracic counter-rotation opposes pelvic yaw
        Assert.True(MathF.Sign(run.ChestYaw) == -MathF.Sign(run.PelvisYaw));
    }

    [Fact]
    public void CrouchAndCrouchMove_LowerPelvisRearwardAndDownwardLiftStanceHipCurlBackAndRaiseArms()
    {
        var stand = ParametricGaitModel.Evaluate(new ParametricGaitInput
        {
            Speed = 1.4f, WalkSpeed = 2.2f, RunSpeed = 5.5f,
            Phase = 0.25f, StrideAmount = 1f, Crouch = 0f, GaitWeight = 1f
        });
        // Phase 0.25: Left leg in stance driving across ground, Right leg advancing forward
        var crouchMove = ParametricGaitModel.Evaluate(new ParametricGaitInput
        {
            Speed = 1.0f, WalkSpeed = 2.2f, RunSpeed = 5.5f,
            Phase = 0.25f, StrideAmount = 1f, Crouch = 1f, GaitWeight = 1f
        });

        // Pelvis drops BOTH downwards AND rearwards (crouch-walk raises butt slightly higher than idle half-kneel!)
        Assert.True(crouchMove.PelvisDropY < -0.32f);
        Assert.True(crouchMove.PelvisForwardZ < -0.05f);

        // Stance-side (Left) hip rises (+Z roll) as knee & calf push across ground; opposite (Right) hip rotates forward (+Y yaw)!
        Assert.True(crouchMove.PelvisRoll > 8f * (MathF.PI / 180f));
        Assert.True(crouchMove.PelvisYaw > 8f * (MathF.PI / 180f));

        // Back is curled smoothly across BOTH lumbar spine and thoracic chest
        Assert.True(crouchMove.SpinePitch > 20f * (MathF.PI / 180f));
        Assert.True(crouchMove.ChestPitch > 16f * (MathF.PI / 180f));

        // Arms stay compact & tucked back beside crouched ribs/thighs (never reaching straight out forward like a zombie!)
        Assert.True(crouchMove.LeftArm.UpperDir.Y < -0.72f && crouchMove.LeftArm.UpperDir.Z < -0.20f);
        Assert.True(crouchMove.LeftArm.ElbowFlexRad > 48f * (MathF.PI / 180f));
        Assert.True(crouchMove.StrideScale < stand.StrideScale);
    }

    [Fact]
    public void FrontCrawl_UsesGroundedElbowsFrogDrawnKneesAndContralateralCycle()
    {
        var lSh = new Vector3(0.18f, 0.24f, 0.26f);
        var rSh = new Vector3(-0.18f, 0.24f, 0.26f);
        var lHip = new Vector3(0.12f, 0.17f, -0.18f);
        var rHip = new Vector3(-0.12f, 0.17f, -0.18f);

        // Phase 0.25: Left Arm & Right Leg in Stance (grounded pull/push); Right Arm & Left Leg in Swing (lifted reach/frog-draw)
        var s = ParametricCrawlModel.Evaluate(new ParametricCrawlInput
        {
            Phase = 0.25f, StrideAmount = 1f, SupineBlend = 0f, HasLeftLeg = true, HasRightLeg = true
        }, lSh, rSh, lHip, rHip);

        // Prone trunk pitched forward (> 80 deg), head & spine form nearly a straight horizontal line (Image 2: ~-15 deg gaze)
        Assert.True(s.TrunkPitchRad > 80f * (MathF.PI / 180f));
        Assert.True(s.NeckPitchRad < -8f * (MathF.PI / 180f) && s.NeckPitchRad > -25f * (MathF.PI / 180f));
        Assert.False(s.UseEndIkForLegs);

        // Contralateral pairing: Left Elbow & Right Knee grounded, Right Elbow & Left Knee lifted in swing
        Assert.True(s.LeftArm.MidGrounded);
        Assert.True(s.RightLeg.MidGrounded);
        Assert.False(s.RightArm.MidGrounded);
        Assert.False(s.LeftLeg.MidGrounded);

        // Swinging elbow & knee lift clearly above grounded counterparts
        Assert.True(s.RightArm.MidJoint.Y > s.LeftArm.MidJoint.Y + 0.05f);
        Assert.True(s.LeftLeg.MidJoint.Y > s.RightLeg.MidJoint.Y + 0.02f);

        // Low-crawl knee draws compactly under/beside the lifted hip (Image 2: 0.16..0.24 m, NOT wide frog splay!)
        Assert.InRange(MathF.Abs(s.LeftLeg.MidJoint.X), 0.16f, 0.24f);
        Assert.True(s.HipHeight > 0.25f, $"Active tabletop ladder crawl must lift belly cleanly off floor (got {s.HipHeight:0.000}).");
    }

    [Fact]
    public void BackCrawl_IsSupineWithGroundedRearElbowsElevatedKneesAndGroundedHeels()
    {
        var lSh = new Vector3(0.18f, 0.32f, -0.34f);
        var rSh = new Vector3(-0.18f, 0.32f, -0.34f);
        var lHip = new Vector3(0.12f, 0.18f, 0.06f);
        var rHip = new Vector3(-0.12f, 0.18f, 0.06f);

        var s = ParametricCrawlModel.Evaluate(new ParametricCrawlInput
        {
            Phase = 0.25f, StrideAmount = 1f, SupineBlend = 1f, HasLeftLeg = true, HasRightLeg = true
        }, lSh, rSh, lHip, rHip);

        // Supine trunk stays pitched flat with head at +Z and rolled 180 deg onto back (SpineRollRad = PI -> ZERO head<->feet swap!)
        // Negative character-space X neck pitch tucks chin UP looking forward over knees (never arched backward into ground!).
        Assert.True(MathF.Abs(s.SpineRollRad - MathF.PI) < 0.05f, "Supine crawl must roll 180 deg longitudinally instead of flipping head & feet!");
        Assert.True(s.TrunkPitchRad > 75f * (MathF.PI / 180f), "Supine head must remain at +Z with back flat & grounded.");
        Assert.True(s.NeckPitchRad < -20f * (MathF.PI / 180f));
        Assert.True(s.UseEndIkForLegs);

        // Left Elbow & Right Heel grounded on opposite diagonal; Right Elbow & Left Heel lifted in swing
        Assert.True(s.LeftArm.MidGrounded);
        Assert.True(s.RightLeg.EndGrounded);
        Assert.False(s.RightArm.MidGrounded);
        Assert.False(s.LeftLeg.EndGrounded);

        // Rear elbows sit under shoulders; knees stay elevated high above grounded heels at -Z
        Assert.True(s.LeftArm.MidJoint.Z < lSh.Z + 0.12f);
        Assert.True(s.RightLeg.MidJoint.Y > 0.35f);
        Assert.True(s.RightLeg.EndEffector.Y < 0.12f);
        Assert.True(s.LeftLeg.EndEffector.Y > s.RightLeg.EndEffector.Y + 0.05f);

        // Smooth front <-> back transition rolls longitudinally around spine (~90 deg at 0.5) without swapping head & feet!
        var mid = ParametricCrawlModel.Evaluate(new ParametricCrawlInput
        {
            Phase = 0.25f, StrideAmount = 1f, SupineBlend = 0.5f, HasLeftLeg = true, HasRightLeg = true
        }, lSh, rSh, lHip, rHip);
        Assert.True(float.IsFinite(mid.TrunkPitchRad) && float.IsFinite(mid.SpineRollRad));
        Assert.True(MathF.Abs(mid.SpineRollRad - MathF.PI * 0.5f) < 0.15f);
        Assert.True(mid.TrunkPitchRad > 55f * (MathF.PI / 180f), "Mid-transition roll must keep head at +Z instead of pitching through upright!");
    }

    [Fact]
    public void Roll_WalkDriveLaunchesDiveLeap_CatchesFloorWithHands_AndTransitionsToShoulderRoll()
    {
        var cfg = ProceduralMotionConfigComponent.Default;
        var move = new CombatMovementComponent();
        Vector3 fwd = Vector3.UnitZ, right = -Vector3.UnitX, up = Vector3.UnitY;
        MovementManeuvers.StartRoll(ref move, fwd, 1.9f, fwd, right, fromCrouch: false);

        // 1. Starts in WalkDrive: feet stay walking (BlendWeight == 0, RollAngle == 0) until speed reaches DiveLeapMinSpeed!
        Assert.Equal(RollStyle.WalkDrive, move.RollStyle);
        var walkDrivePose = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 0f, SubPhase = 0.2f, RollHeadingRad = 0f, Style = RollStyle.WalkDrive, Config = cfg
        });
        Assert.Equal(0f, walkDrivePose.BlendWeight);
        Assert.True(walkDrivePose.FeetPlanted);

        // 2. Step at 60 Hz through the complete WalkDrive -> DiveLeap -> HandCatch -> Tucked -> upright stand-up!
        Vector3 hVel = fwd * 1.9f;
        var tapIntent = new MovementIntent { Roll = false };
        bool sawDive = false, sawCatch = false, sawTuck = false;
        float prevSpin = 0f;
        for (int i = 0; i < 140 && move.Maneuver == Maneuver.Roll; i++)
        {
            var slope = MovementManeuvers.ApplyRollForces(ref move, tapIntent, up, up, fwd, Vector3.Zero, 1f / 60f, ref hVel, cfg);
            MovementManeuvers.AdvanceRollFromVelocity(ref move, hVel, slope, fwd, right, 1f / 60f, cfg);
            if (move.RollStyle == RollStyle.DiveLeap) sawDive = true;
            if (move.RollStyle == RollStyle.HandCatch) sawCatch = true;
            if (move.RollStyle == RollStyle.Tucked) sawTuck = true;
            if (move.Maneuver == Maneuver.Roll && move.RollStyle != RollStyle.WalkDrive)
            {
                var sample = ParametricRollModel.Evaluate(new ParametricRollInput
                {
                    RollAngleDeg = move.RollAngle, SubPhase = move.RollSubPhase, RollHeadingRad = move.RollHeading, Style = move.RollStyle, Config = cfg
                });
                Assert.True(sample.SpinAngleRad >= prevSpin - 1e-4f, $"Roll reversed from {prevSpin} to {sample.SpinAngleRad}!");
                prevSpin = sample.SpinAngleRad;
            }
        }
        Assert.True(sawDive && sawCatch && sawTuck);
        Assert.Equal(Maneuver.None, move.Maneuver);
        Assert.True(prevSpin > 5.8f, $"Dive-roll did not finish upright (stopped at {prevSpin * 180f / MathF.PI:0.0} deg)!");

        // 3. DiveLeap lifts CoM cleanly airborne in a parabolic forward arc while arms reach forward-down!
        var diveMid = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 30f, SubPhase = 0.5f, RollHeadingRad = 0f, Style = RollStyle.DiveLeap, Config = cfg
        });
        Assert.True(diveMid.Airborne);
        Assert.True(diveMid.HipPosChar.Y > 0.96f); // Parabolic dive-leap lift above standing hip height!
        Assert.True(diveMid.LeftHandTargetChar.Z > 0.35f && diveMid.LeftFootTargetChar.Z < -0.25f);

        // 4. HandCatch plants hands on floor while chin tucks safely to chest & off-axis!
        var catchMid = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 92f, SubPhase = 0.5f, RollHeadingRad = 0f, Style = RollStyle.HandCatch, Config = cfg
        });
        Assert.True(catchMid.HandsPlanted);
        Assert.True(catchMid.LeftHandTargetChar.Y < 0.08f);
        Assert.True(catchMid.NeckPitchRad > 30f * (MathF.PI / 180f));
        Assert.True(MathF.Abs(catchMid.NeckYawRad) > 20f * (MathF.PI / 180f));
    }

    [Fact]
    public void Roll_SweepingHeading360Degrees_BlendsContinuouslyWithZeroSnaps()
    {
        ParametricRollSample prev = default;
        bool hasPrev = false;
        for (int deg = -180; deg <= 180; deg += 5)
        {
            var s = ParametricRollModel.Evaluate(new ParametricRollInput
            {
                RollAngleDeg = 160f,
                RollHeadingRad = deg * (MathF.PI / 180f),
                Style = RollStyle.Tucked,
                Continues = true,
                RollRadius = 0.45f,
            });
            if (hasPrev)
            {
                Assert.True((s.LeftArm.EndTarget - prev.LeftArm.EndTarget).Length() < 0.06f, $"LeftArm snapped at heading {deg} deg");
                Assert.True((s.RightArm.EndTarget - prev.RightArm.EndTarget).Length() < 0.06f, $"RightArm snapped at heading {deg} deg");
                Assert.True((s.LeftLeg.EndTarget - prev.LeftLeg.EndTarget).Length() < 0.06f, $"LeftLeg snapped at heading {deg} deg");
                Assert.True(MathF.Abs(s.NeckYawRad - prev.NeckYawRad) < 0.25f, $"NeckYaw snapped at heading {deg} deg");
                Assert.True(MathF.Abs(s.DiagonalLeadYawRad - prev.DiagonalLeadYawRad) < 0.15f, $"DiagLead snapped at heading {deg} deg");
            }
            prev = s;
            hasPrev = true;
        }
    }

    [Fact]
    public void Roll_HorizontalWrapsArmsAcrossShoulders_VerticalDonkeyTucksHeadOffAxisAndLegsToChest()
    {
        // Horizontal side roll (+90 deg left): arms wrap across opposite shoulders, head tucked & turned away from mat!
        var sideRoll = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 160f, RollHeadingRad = MathF.PI * 0.5f, Style = RollStyle.Tucked, Continues = true, RollRadius = 0.45f
        });
        Assert.True(sideRoll.HorizontalFactor > 0.9f);
        Assert.True(sideRoll.LeftArm.EndTarget.X < -0.10f);  // Left hand wrapped across to right shoulder (-X)
        Assert.True(sideRoll.RightArm.EndTarget.X > 0.10f);  // Right hand wrapped across to left shoulder (+X)
        Assert.True(sideRoll.NeckPitchRad > 35f * (MathF.PI / 180f));
        Assert.True(MathF.Abs(sideRoll.NeckYawRad) > 25f * (MathF.PI / 180f));
        Assert.True(sideRoll.LeftLeg.MidTarget.Y > 0.05f);   // Knees tucked tightly into chest

        // Vertical forward donkey roll (0 deg): diagonal shoulder lead keeps neck crown off the mat, head turned off-axis!
        var fwdRoll = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 160f, RollHeadingRad = 0f, Style = RollStyle.Tucked, Continues = true, RollRadius = 0.45f
        });
        Assert.True(fwdRoll.HorizontalFactor < 0.05f);
        Assert.True(MathF.Abs(fwdRoll.DiagonalLeadYawRad) > 10f * (MathF.PI / 180f));
        Assert.True(fwdRoll.NeckPitchRad > 35f * (MathF.PI / 180f));
        Assert.True(MathF.Abs(fwdRoll.NeckYawRad) > 25f * (MathF.PI / 180f));
        Assert.True(fwdRoll.LeftLeg.MidTarget.Y > 0.05f);
    }

    [Fact]
    public void Roll_ReleaseExit_GymnastHandPushLeapWhenUpsideDown_StandsUpWhenLegsOnGround()
    {
        var cfg = ProceduralMotionConfigComponent.Default;
        Vector3 fwd = Vector3.UnitZ, right = -Vector3.UnitX;

        // Case 1: Release Ctrl at 155 deg (upside down — cannot just stand up!) -> Gymnast HandPushLeap!
        var inverted = new CombatMovementComponent();
        MovementManeuvers.StartRoll(ref inverted, fwd, 4.5f, fwd, right, fromCrouch: false);
        inverted.RollStyle = RollStyle.Tucked;
        inverted.RollAngle = 155f;
        inverted.RollHeld = false;
        MovementManeuvers.AdvanceRollFromVelocity(ref inverted, fwd * 4.5f, Vector3.Zero, fwd, right, 0.016f, cfg);
        Assert.Equal(RollStyle.HandPushLeap, inverted.RollStyle);

        // Blocking subphase (subU = 0.10): hands plant firmly on the floor to fire the repulsion block!
        var blockPose = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 175f, SubPhase = 0.10f, RollHeadingRad = 0f, Style = RollStyle.HandPushLeap, Config = cfg
        });
        Assert.True(blockPose.HandsPlanted);
        Assert.True(blockPose.LeftHandTargetChar.Y < 0.08f);

        // Post-flight gymnast parabola (subU = 0.62): hands push off floor, CoM arcs high airborne (> 1.15 m)!
        var flightApex = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 270f, SubPhase = 0.62f, RollHeadingRad = 0f, Style = RollStyle.HandPushLeap, Config = cfg
        });
        Assert.True(flightApex.Airborne);
        Assert.False(flightApex.HandsPlanted);
        Assert.True(flightApex.HipPosChar.Y > 1.15f);

        // Changing live ProceduralMotionConfigComponent parameters immediately changes the leap arc height!
        var tallCfg = cfg;
        tallCfg.HandPushJumpHeight = 0.85f;
        var tallApex = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 270f, SubPhase = 0.62f, RollHeadingRad = 0f, Style = RollStyle.HandPushLeap, Config = tallCfg
        });
        Assert.True(tallApex.HipPosChar.Y > flightApex.HipPosChar.Y + 0.25f);

        // Case 2: Release Ctrl at 270 deg (legs coming onto ground) -> stays Tucked uncoiling into momentum stand-up!
        var legsDown = new CombatMovementComponent();
        MovementManeuvers.StartRoll(ref legsDown, fwd, 4.5f, fwd, right, fromCrouch: false);
        legsDown.RollStyle = RollStyle.Tucked;
        legsDown.RollAngle = 270f;
        legsDown.RollHeld = false;
        MovementManeuvers.AdvanceRollFromVelocity(ref legsDown, fwd * 4.5f, Vector3.Zero, fwd, right, 0.016f, cfg);
        Assert.Equal(RollStyle.Tucked, legsDown.RollStyle);
        Assert.False(legsDown.RollContinues);
    }

    [Fact]
    public void Roll_SpeedChangesLaunchAngleUpVsForward_AndLocksFeetAndHandsDuringPushOffExtension()
    {
        var cfg = ProceduralMotionConfigComponent.Default;

        // 1. DiveLeap takeoff push-off (subU <= 0.34): feet lock to floor while pelvis drives away extending legs!
        var pushStart = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 4f, SubPhase = 0.06f, RollHeadingRad = 0f, Style = RollStyle.DiveLeap, Speed = 3.6f, Config = cfg
        });
        var pushEnd = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 18f, SubPhase = 0.30f, RollHeadingRad = 0f, Style = RollStyle.DiveLeap, Speed = 3.6f, Config = cfg
        });
        Assert.True(pushStart.FootPushOffLock && pushStart.FeetPlanted && !pushStart.Airborne);
        Assert.True(pushEnd.FootPushOffLock && pushEnd.FeetPlanted && !pushEnd.Airborne);
        Assert.True(pushStart.LeftFootTargetChar.Y <= 0.12f && pushEnd.LeftFootTargetChar.Y <= 0.12f);
        float legDistStart = (pushStart.HipPosChar - pushStart.LeftFootTargetChar).Length();
        float legDistEnd = (pushEnd.HipPosChar - pushEnd.LeftFootTargetChar).Length();
        Assert.True(legDistEnd > legDistStart + 0.08f, $"Expected leg extension during push-off ({legDistStart:0.00} -> {legDistEnd:0.00})");

        // 2. Speed responsiveness on DiveLeap: slow speed = more UP (higher elevation & apex), fast speed = more FORWARD (longer reach & lower apex)!
        var slowDive = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 32f, SubPhase = 0.65f, RollHeadingRad = 0f, Style = RollStyle.DiveLeap, Speed = 2.0f, Config = cfg
        });
        var fastDive = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 48f, SubPhase = 0.65f, RollHeadingRad = 0f, Style = RollStyle.DiveLeap, Speed = 6.5f, Config = cfg
        });
        Assert.True(slowDive.Airborne && !slowDive.FootPushOffLock);
        Assert.True(fastDive.Airborne && !fastDive.FootPushOffLock);
        Assert.True(slowDive.LaunchElevationRad > fastDive.LaunchElevationRad + 0.25f, "Low speed should launch steeper UP than high speed!");
        Assert.True(slowDive.HipPosChar.Y > fastDive.HipPosChar.Y + 0.10f, "Low speed dive should arc higher UP than sprint dive!");
        Assert.True(fastDive.LeftHandTargetChar.Z > slowDive.LeftHandTargetChar.Z + 0.12f, "High speed dive should reach further FORWARD!");

        // 3. HandCatch & HandPushLeap block lock hands to floor, and HandPushLeap also tilts UP (slow) vs FORWARD (fast)!
        var slowPushBlock = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 175f, SubPhase = 0.12f, RollHeadingRad = 0f, Style = RollStyle.HandPushLeap, Speed = 2.0f, Config = cfg
        });
        var slowPushApex = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 270f, SubPhase = 0.62f, RollHeadingRad = 0f, Style = RollStyle.HandPushLeap, Speed = 2.0f, Config = cfg
        });
        var fastPushApex = ParametricRollModel.Evaluate(new ParametricRollInput
        {
            RollAngleDeg = 270f, SubPhase = 0.62f, RollHeadingRad = 0f, Style = RollStyle.HandPushLeap, Speed = 6.5f, Config = cfg
        });
        Assert.True(slowPushBlock.HandGroundLock && slowPushBlock.HandsPlanted && !slowPushBlock.Airborne);
        Assert.True(!slowPushApex.HandGroundLock && slowPushApex.Airborne);
        Assert.True(slowPushApex.LaunchElevationRad > fastPushApex.LaunchElevationRad + 0.25f);
        Assert.True(slowPushApex.HipPosChar.Y > fastPushApex.HipPosChar.Y + 0.12f);
        Assert.True(fastPushApex.HipPosChar.Z > slowPushApex.HipPosChar.Z + 0.05f);
    }

    [Fact]
    public void Crouch_LeansHeadForwardToCounterbalanceComAndZeroesTorsoWaddle()
    {
        var crouchMove = ParametricGaitModel.Evaluate(new ParametricGaitInput
        {
            Speed = 1.0f, WalkSpeed = 2.2f, RunSpeed = 5.5f,
            Phase = 0.25f, StrideAmount = 1f, Crouch = 1f, GaitWeight = 1f
        });

        // Head effector leans strongly forward (+Z >= 0.22 m) to counterbalance rearward hips (-0.15 m), centered at X == 0!
        Assert.True(crouchMove.HeadTargetOffset.Z >= 0.22f);
        Assert.Equal(0f, crouchMove.HeadTargetOffset.X);
        // Spine counter-rolls 100% against pelvic roll so torso & head do not waddle while hips lift/transfer!
        Assert.True(MathF.Abs(crouchMove.SpineRoll + crouchMove.PelvisRoll) < 1e-4f);
    }

    [Fact]
    public void Handstand_PlantsHandsOnFloor_KicksUpInverted_AndActivelyCounterBalancesLegs()
    {
        // 1. ArchPlant reaches and plants both hands on floor while keeping feet planted behind!
        var archEnd = ParametricHandstandModel.Evaluate(new ParametricHandstandInput
        {
            Phase = HandstandPhase.ArchPlant, PhaseTime = 0.28f, RestFootY = 0.11f, RestHipX = 0.10f
        });
        Assert.True(archEnd.HandsPlanted);
        Assert.True(archEnd.FeetPlanted);
        Assert.True(archEnd.LeftHandTarget.Y < 0.08f && archEnd.RightHandTarget.Y < 0.08f);

        // 2. KickUp keeps hands glued to floor anchors while swinging hips to 180 deg inverted & kicking lead leg ahead of trail leg!
        var kickMid = ParametricHandstandModel.Evaluate(new ParametricHandstandInput
        {
            Phase = HandstandPhase.KickUp, PhaseTime = 0.28f, RestFootY = 0.11f, RestHipX = 0.10f
        });
        Assert.True(kickMid.HandsPlanted);
        Assert.True(kickMid.LeftHandTarget.Y < 0.07f && MathF.Abs(kickMid.LeftHandTarget.Z - ParametricHandstandModel.HandMidZ) < 0.01f);
        Assert.True(kickMid.LeftFootTarget.Y > kickMid.RightFootTarget.Y + 0.15f); // Lead leg kicks up ahead of trail leg!

        // 3. Balancing keeps hands pinned flat on ground, straight-arm tall hips (>= 1.05 m), head >= 38 cm clear of floor, and scissors legs!
        var tippedFwd = ParametricHandstandModel.Evaluate(new ParametricHandstandInput
        {
            Phase = HandstandPhase.Balancing, PhaseTime = 1.0f, BalanceTilt = new Vector2(0f, 0.18f), RestFootY = 0.11f, RestHipX = 0.10f
        });
        Assert.True(tippedFwd.HandsPlanted);
        Assert.True(tippedFwd.HipPos.Y >= 1.02f);
        Assert.True(tippedFwd.HeadTarget.Y >= 0.38f);
        Assert.True(MathF.Abs(tippedFwd.LeftFootTarget.Z - tippedFwd.RightFootTarget.Z) > 0.25f); // Active counter-scissor!
    }

    [Fact]
    public void VelocityFacing_BrakingToStop_NeverTurnsYawTowardBrakingVector()
    {
        Vector3 up = Vector3.UnitY;
        const float dt = 1f / 60f;

        // Test stopping from Forward (+Z), Backward (-Z), Left (+X), and Diagonal (+X, +Z) travel!
        Vector3[] directions =
        {
            Vector3.UnitZ,
            -Vector3.UnitZ,
            Vector3.UnitX,
            Vector3.Normalize(new Vector3(1f, 0f, 1f)),
        };

        foreach (var dir in directions)
        {
            var move = new CombatMovementComponent
            {
                VelocityFacing = true,
                Grounded = true,
                PushAccel = 10f,
                BrakeAccel = 10f,
                InstantPush = 0.6f,
                FacingMinSpeed = 0.35f,
                FacingTurnRate = 720f,
            };
            float initialYaw = CombatMovementSystem.YawOf(up, dir);
            move.Yaw = initialYaw;
            Vector3 hVel = dir * 2.2f;

            // Release all movement keys and brake for 1 full second (60 frames) until dead stop.
            var stopIntent = new MovementIntent { Move = Vector2.Zero };
            move.Intent = stopIntent;
            for (int i = 0; i < 60; i++)
            {
                move.HasGroundPush = false;
                move.GroundPush = Vector3.Zero;
                CombatMovementSystem.OvergrowthFree(ref move, stopIntent, Vector3.Zero, up, move.WalkSpeed, dt, ref hVel);
                CombatMovementSystem.StepFacingAndTilt(ref move, hVel, up, dt);
            }

            Assert.True(hVel.Length() < 1e-4f, $"Expected full stop, got speed {hVel.Length()}");
            float yawDriftDeg = MathF.Abs(LaneMath.WrapAngle(move.Yaw - initialYaw)) * (180f / MathF.PI);
            Assert.True(yawDriftDeg < 0.05f, $"Hips turned by {yawDriftDeg:0.00} deg when braking from {dir}!");
        }

        // Starting from complete rest WITH active move intent still turns cleanly toward the pushed direction!
        var startMove = new CombatMovementComponent
        {
            VelocityFacing = true,
            Grounded = true,
            PushAccel = 10f,
            BrakeAccel = 10f,
            InstantPush = 0.6f,
            FacingMinSpeed = 0.35f,
            FacingTurnRate = 720f,
            Yaw = 0f,
        };
        Vector3 startVel = Vector3.Zero;
        var pushRight = new MovementIntent { Move = new Vector2(1f, 0f) };
        startMove.Intent = pushRight;
        CombatMovementSystem.OvergrowthFree(ref startMove, pushRight, Vector3.UnitX, up, startMove.WalkSpeed, dt, ref startVel);
        CombatMovementSystem.StepFacingAndTilt(ref startMove, startVel, up, dt);
        Assert.True(startMove.Yaw > 0.05f, "Starting from rest with push intent should begin turning toward push.");
    }

    [Fact]
    public void RightingAndCrawlTransitions_UseWholeBodyElbowsHandsKneesFeet_AndFixCrawlMovementInterference()
    {
        var cfg = ProceduralMotionConfigComponent.Default;

        // 1. ProneToStand uses elbows -> hands+knees quadruped -> asymmetric half-kneeling (trail knee + lead foot + thigh brace) -> stand!
        var proneStart = ParametricRightingModel.Evaluate(new ParametricRightingInput { Transition = PostureTransition.ProneToStand, Phase = 0.05f, Mirror = 1f, Config = cfg });
        var quadruped = ParametricRightingModel.Evaluate(new ParametricRightingInput { Transition = PostureTransition.ProneToStand, Phase = 0.42f, Mirror = 1f, Config = cfg });
        var halfKneel = ParametricRightingModel.Evaluate(new ParametricRightingInput { Transition = PostureTransition.ProneToStand, Phase = 0.72f, Mirror = 1f, Config = cfg });
        var stoodUp = ParametricRightingModel.Evaluate(new ParametricRightingInput { Transition = PostureTransition.ProneToStand, Phase = 1.00f, Mirror = 1f, Config = cfg });

        Assert.True(proneStart.LeftArm.MidGrounded && proneStart.RightArm.MidGrounded); // Elbows grounded
        Assert.True(proneStart.LeftLeg.MidGrounded && proneStart.RightLeg.MidGrounded); // Knees grounded
        Assert.True(quadruped.LeftArm.EndGrounded && quadruped.RightArm.EndGrounded);   // Both hands locked in quadruped
        Assert.True(quadruped.LeftLeg.MidGrounded && quadruped.RightLeg.MidGrounded);   // Both knees locked under hips
        Assert.True(halfKneel.RightLeg.MidGrounded && !halfKneel.LeftLeg.MidGrounded);  // Trail knee kneeling, lead knee raised over lead foot!
        Assert.True(halfKneel.LeftLeg.EndGrounded && halfKneel.LeftLeg.EndPosChar.Z > 0.15f); // Lead foot planted ahead
        Assert.True(halfKneel.LeftArm.EndPosChar.Y > 0.30f && halfKneel.RightArm.EndGrounded); // Lead hand braces on thigh, trail hand supports on floor!
        Assert.True(stoodUp.HipPosChar.Y > 0.90f && stoodUp.LeftLeg.EndGrounded && stoodUp.RightLeg.EndGrounded);

        // 2. SupineToStand rolls longitudinally onto side/elbow (SpineRoll: 180° -> 92° -> 0°) without flipping head<->feet!
        var sideRoll = ParametricRightingModel.Evaluate(new ParametricRightingInput { Transition = PostureTransition.SupineToStand, Phase = 0.28f, Mirror = 1f, Config = cfg });
        var supineUp = ParametricRightingModel.Evaluate(new ParametricRightingInput { Transition = PostureTransition.SupineToStand, Phase = 1.00f, Mirror = 1f, Config = cfg });
        Assert.InRange(MathF.Abs(sideRoll.TrunkLongitudinalRollRad), 50f * (MathF.PI / 180f), 130f * (MathF.PI / 180f));
        Assert.True(sideRoll.RightArm.MidGrounded); // Near elbow bearing weight on floor during asymmetric side-roll
        Assert.True(supineUp.HipPosChar.Y > 0.90f);

        // 3. BeginGetUp routes FaceUp/FaceDown into unified PostureTransition with zero conflicting CrouchHold double-timer!
        var move = new CombatMovementComponent { VelocityFacing = true, Grounded = true, FacingTurnRate = 720f };
        MovementManeuvers.BeginGetUp(ref move, quick: false, settle: 0.2f, kind: GetUpKind.FaceUp);
        Assert.Equal(PostureTransition.SupineToStand, move.PostureTransition);
        Assert.Equal(0f, move.CrouchHold);
        Assert.False(move.GetUpSpring);
        Assert.True(move.GettingUp);

        // Smooth clearance height interpolation during transition (no 1-frame 0.45 <-> 1.65 m snap!)
        float hStart = CombatMovementSystem.ComputeClearanceHeight(in move);
        move.PosturePhase = 0.5f;
        float hMid = CombatMovementSystem.ComputeClearanceHeight(in move);
        move.PosturePhase = 1.0f;
        float hEnd = CombatMovementSystem.ComputeClearanceHeight(in move);
        Assert.True(hStart < hMid && hMid < hEnd);

        // 4. Back Crawl scuttling backward (-Z) does NOT violently spin Yaw 180 deg, and crawl turn rate is bounded (~145 deg/s)!
        var crawl = new CombatMovementComponent { VelocityFacing = true, Grounded = true, Mode = MovementMode.Crawl, CrawlHeld = true, CrawlSupine = true, FacingTurnRate = 720f, Yaw = 0f };
        Vector3 backVel = -Vector3.UnitZ * 0.9f;
        CombatMovementSystem.StepFacingAndTilt(ref crawl, backVel, Vector3.UnitY, 0.05f);
        Assert.True(MathF.Abs(crawl.Yaw) < 0.01f, $"Back crawl should scuttle head-first without spinning 180 deg (yaw={crawl.Yaw})!");

        crawl.CrawlSupine = false; // Front crawl turning right (+X): bounded to <= ~145 deg/s
        CombatMovementSystem.StepFacingAndTilt(ref crawl, Vector3.UnitX * 1.0f, Vector3.UnitY, 0.10f);
        float turnedDeg = MathF.Abs(crawl.Yaw) * (180f / MathF.PI);
        Assert.InRange(turnedDeg, 10f, 16f); // ~14.5 deg in 0.1s (NOT 72 deg at 720 deg/s!)
    }

    [Fact]
    public void MgsvMovement_BrakingSlidePivot180AndDolphinDive_RespondImmediatelyAndTransferForce()
    {
        var cfg = ProceduralMotionConfigComponent.Default;
        Vector3 up = Vector3.UnitY, fwd = Vector3.UnitZ, right = -Vector3.UnitX;

        // 1. Braking slide pose: low grounded pelvis, lead leg shoots ahead with heel-dig dorsiflexion, chest coiled athletically!
        var brakeMid = ParametricBrakePivotModel.Evaluate(new ParametricBrakePivotInput
        {
            Action = LocomotionAction.BrakeStop, Phase = 0.45f, EntrySpeed = 5.5f, Mirror = 1f
        });
        Assert.True(brakeMid.Active);
        Assert.True(brakeMid.HipPosChar.Y < 0.75f);
        Assert.True(brakeMid.TrunkPitchRad < -6f * (MathF.PI / 180f));
        Assert.True(brakeMid.LeftFootChar.Z > 0.45f);
        Assert.True(brakeMid.LeftAnklePitchRad < -18f * (MathF.PI / 180f)); // Dorsiflexed heel dig

        // 2. Pivot180: braking slide phase -> ground-locked pivot foot push-off leaning forward into opposite run!
        var pivBrake = ParametricBrakePivotModel.Evaluate(new ParametricBrakePivotInput { Action = LocomotionAction.Pivot180, Phase = 0.30f, EntrySpeed = 5.5f, Mirror = 1f });
        var pivPush = ParametricBrakePivotModel.Evaluate(new ParametricBrakePivotInput { Action = LocomotionAction.Pivot180, Phase = 0.76f, EntrySpeed = 5.5f, Mirror = 1f });
        Assert.False(pivBrake.PivotFootLocked);
        Assert.True(pivPush.PivotFootLocked);
        Assert.True(pivPush.TrunkPitchRad > 10f * (MathF.PI / 180f));
        Assert.True(pivPush.LeftFootChar.Z < -0.25f); // Planted pivot foot pushing behind hips!

        // 3. MGSV Dolphin Dive: foot push-off lock -> horizontal flight -> forearm/elbow cushion -> exact prone crawl rest!
        var divePush = ParametricDiveModel.Evaluate(new ParametricDiveInput { Phase = 0.08f, Speed = 5.8f });
        var diveFly = ParametricDiveModel.Evaluate(new ParametricDiveInput { Phase = 0.35f, Speed = 5.8f });
        var diveEnd = ParametricDiveModel.Evaluate(new ParametricDiveInput { Phase = 1.00f, Speed = 5.8f });
        Assert.True(divePush.FootPushOffLock && !divePush.Airborne);
        Assert.True(diveFly.Airborne && diveFly.TrunkPitchRad > 62f * (MathF.PI / 180f));
        Assert.True(diveEnd.ForearmsGrounded && MathF.Abs(diveEnd.HipPosChar.Y - 0.165f) < 0.01f);

        // 4. Controller physics: reversing >115 deg at sprint triggers Pivot180, bleeds forward speed, then whips 180 deg & accelerates back!
        var mv = new CombatMovementComponent { VelocityFacing = true, Grounded = true, WalkSpeed = 2.2f, RunSpeed = 5.5f, FacingTurnRate = 720f };
        Vector3 hVel = fwd * 5.2f;
        var revIntent = new MovementIntent { Move = new Vector2(0f, -1f), Run = true };
        CombatMovementSystem.StepMgsvGroundMove(ref mv, revIntent, -fwd, up, fwd, right, 5.5f, 1f / 60f, aiming: false, gaitPhase: 0.2f, ref hVel, cfg);
        Assert.Equal(LocomotionAction.Pivot180, mv.LocoAction);
        for (int i = 0; i < 40; i++)
            CombatMovementSystem.StepMgsvGroundMove(ref mv, revIntent, -fwd, up, fwd, right, 5.5f, 1f / 60f, aiming: false, gaitPhase: 0.2f, ref hVel, cfg);
        Assert.Equal(LocomotionAction.None, mv.LocoAction);
        Assert.True(Vector3.Dot(hVel, -fwd) > 2.0f, $"Pivot180 should launch cleanly in opposite direction (vel={hVel})!");

        // 5. BrakeStop cancels on frame 1 the moment the player presses a movement key!
        mv.LocoAction = LocomotionAction.BrakeStop;
        mv.LocoActionTime = 0.05f;
        mv.LocoActionDuration = 0.35f;
        hVel = fwd * 4.5f;
        CombatMovementSystem.StepMgsvGroundMove(ref mv, new MovementIntent { Move = new Vector2(1f, 0f) }, right, up, fwd, right, 4.0f, 1f / 60f, aiming: false, gaitPhase: 0f, ref hVel, cfg);
        Assert.Equal(LocomotionAction.None, mv.LocoAction);

        // 6. DolphinDive tap settles into Prone Crawl; holding Roll past 0.14s upgrades cleanly into Parkour DiveLeap!
        mv.LocoAction = LocomotionAction.DolphinDive;
        mv.LocoActionTime = 0.15f;
        mv.LocoActionDuration = 0.62f;
        mv.LocoActionDir = fwd;
        mv.DiveHoldTime = 0.15f;
        hVel = fwd * 5.8f;
        CombatMovementSystem.StepMgsvGroundMove(ref mv, new MovementIntent { Roll = true }, fwd, up, fwd, right, 5.5f, 1f / 60f, aiming: false, gaitPhase: 0f, ref hVel, cfg);
        Assert.Equal(Maneuver.Roll, mv.Maneuver);
        Assert.Equal(RollStyle.DiveLeap, mv.RollStyle);
        Assert.Equal(LocomotionAction.None, mv.LocoAction);
    }

    [Fact]
    public void Jump_ProximalToDistalCMJ_RunningLongJump_AndShockAbsorbingLanding()
    {
        var cfg = ProceduralMotionConfigComponent.Default;
        const float deg = MathF.PI / 180f;

        // 1. Standing Vertical CMJ (Bobbert 1988; Lees 2004):
        //    Countermovement gather drops pelvis, swings arms back, locks BOTH feet on floor!
        var cmjGather = ParametricJumpModel.Evaluate(new ParametricJumpInput
        {
            Phase = JumpPhase.Takeoff,
            PhaseTime = 0.050f, // ~45% of 0.11s takeoff (peak countermovement dip)
            TakeoffDuration = 0.11f,
            TakeoffSpeed = 0f,
            HorizontalSpeed = 0f,
            Mirror = 1f,
            Config = cfg,
        });
        Assert.True(cmjGather.Active);
        Assert.True(cmjGather.LeftFootLocked && cmjGather.RightFootLocked, "Vertical CMJ takeoff must lock BOTH feet.");
        Assert.True(cmjGather.HipPosChar.Y < 0.85f, $"Countermovement gather should dip pelvis below 0.85m (got {cmjGather.HipPosChar.Y:0.000}).");
        Assert.True(cmjGather.LeftHandChar.Z < 0f && cmjGather.RightHandChar.Z < 0f, "Arms must swing backward during CMJ countermovement.");
        Assert.True(cmjGather.LeftAnklePitchRad < -8f * deg, "Ankles should dorsiflex during countermovement dip.");

        //    End of CMJ takeoff: proximal-to-distal extension lifts pelvis high, whips arms overhead, and plantarflexes BOTH ankles for toe-off!
        var cmjToeOff = ParametricJumpModel.Evaluate(new ParametricJumpInput
        {
            Phase = JumpPhase.Takeoff,
            PhaseTime = 0.108f, // 98% of takeoff (peak plantarflexion toe-off)
            TakeoffDuration = 0.11f,
            TakeoffSpeed = 0f,
            HorizontalSpeed = 0f,
            Mirror = 1f,
            Config = cfg,
        });
        Assert.True(cmjToeOff.HipPosChar.Y > 0.98f, $"CMJ triple extension should elevate pelvis above rest (got {cmjToeOff.HipPosChar.Y:0.000}).");
        Assert.True(cmjToeOff.LeftHandChar.Y > cmjToeOff.HipPosChar.Y + 0.55f, "Arms should thrust forcefully upward at toe-off.");
        Assert.True(cmjToeOff.LeftAnklePitchRad > 22f * deg && cmjToeOff.RightAnklePitchRad > 22f * deg,
            $"Both ankles must plantarflex >22 deg at toe-off (got L={cmjToeOff.LeftAnklePitchRad / deg:0.0}, R={cmjToeOff.RightAnklePitchRad / deg:0.0}).");

        // 2. Running Long Jump (Lees, Graham-Smith & Fowler 1994, 2005):
        //    Asymmetric single-leg takeoff plant + explosive opposite lead-knee drive!
        var runTakeoff = ParametricJumpModel.Evaluate(new ParametricJumpInput
        {
            Phase = JumpPhase.Takeoff,
            PhaseTime = 0.060f, // Late extension of 0.07s running takeoff
            TakeoffDuration = 0.07f,
            TakeoffSpeed = 5.5f,
            HorizontalSpeed = 5.5f,
            Mirror = 1f, // Left takeoff foot, Right lead knee
            Config = cfg,
        });
        Assert.True(runTakeoff.LeftFootLocked && !runTakeoff.RightFootLocked,
            "Running long jump late takeoff must lock ONLY the takeoff leg while the lead leg drives upward.");
        Assert.True(runTakeoff.RightFootChar.Y > runTakeoff.LeftFootChar.Y + 0.08f,
            "Lead leg must already rise above the trailing takeoff foot.");

        var runAscent = ParametricJumpModel.Evaluate(new ParametricJumpInput
        {
            Phase = JumpPhase.Ascent,
            VerticalVelocity = 4.6f,
            TakeoffSpeed = 5.5f,
            HorizontalSpeed = 5.8f,
            Mirror = 1f,
            Config = cfg,
        });
        Assert.True(runAscent.Airborne && !runAscent.LeftFootLocked && !runAscent.RightFootLocked);
        Assert.True(runAscent.RightFootChar.Y > runAscent.LeftFootChar.Y + 0.10f && runAscent.RightFootChar.Z > runAscent.LeftFootChar.Z + 0.45f,
            $"Running ascent must drive lead knee high forward ahead of trailing takeoff leg (R={runAscent.RightFootChar}, L={runAscent.LeftFootChar}).");

        // 3. Continuous Airborne Descent: forefoot pre-tension & forward reach ahead of CoM
        var descent = ParametricJumpModel.Evaluate(new ParametricJumpInput
        {
            Phase = JumpPhase.Descent,
            VerticalVelocity = -4.8f,
            TakeoffSpeed = 2.0f,
            HorizontalSpeed = 2.0f,
            Mirror = 1f,
            Config = cfg,
        });
        Assert.True(descent.LeftAnklePitchRad > 10f * deg && descent.RightAnklePitchRad > 10f * deg,
            "Descent must pre-tension ankles into plantarflexion for forefoot shock absorption.");
        Assert.True(descent.LeftFootChar.Z > 0.10f && descent.RightFootChar.Z > 0.12f,
            "Feet should reach forward on descent to meet the ground.");

        // 4. Shock-Absorbing Landing: higher drop impact speed -> deeper pelvis drop & stronger forward trunk lean!
        var lightLand = ParametricJumpModel.Evaluate(new ParametricJumpInput
        {
            Phase = JumpPhase.Landing,
            PhaseTime = 0.082f, // Peak eccentric compression (~37% of 0.22s)
            ImpactSpeed = 2.5f,
            HorizontalSpeed = 0f,
            Mirror = 1f,
            Config = cfg,
        });
        var heavyLand = ParametricJumpModel.Evaluate(new ParametricJumpInput
        {
            Phase = JumpPhase.Landing,
            PhaseTime = 0.082f,
            ImpactSpeed = 8.5f,
            HorizontalSpeed = 0f,
            Mirror = 1f,
            Config = cfg,
        });
        Assert.True(heavyLand.LeftFootLocked && heavyLand.RightFootLocked, "Both feet must lock to the floor during landing absorption.");
        Assert.True(heavyLand.HipPosChar.Y < lightLand.HipPosChar.Y - 0.10f,
            $"Heavy drop must compress pelvis significantly deeper (heavy={heavyLand.HipPosChar.Y:0.000}, light={lightLand.HipPosChar.Y:0.000}).");
        Assert.True(heavyLand.TrunkPitchRad > lightLand.TrunkPitchRad + 5f * deg,
            "Heavy drop must pitch trunk further forward to shift GRF load off the ACL onto the posterior chain.");
        Assert.True(heavyLand.LeftAnklePitchRad < -14f * deg, "Landing ankles must dorsiflex eccentrically under impact.");
    }

    [Fact]
    public void Parkour5A_VaultClassification_ContextPreservation_AndWallParkourKinematics()
    {
        const float deg = MathF.PI / 180f;

        // 1. Context preservation: moving tangentially along a wall/beam MUST NOT hijack into a grab!
        Vector3 wallN = Vector3.UnitX; // Wall normal pointing +X (wall sits on -X side)
        Vector3 alongWall = Vector3.UnitZ;
        Assert.True(ParkourScanner.ShouldPreserveTangentialRun(alongWall, alongWall * 5.0f, wallN, Vector3.UnitY),
            "Running tangentially along a wall or beam must preserve travel direction instead of grabbing.");
        // Deliberately pushing straight INTO the wall (-wallN = -UnitX) MUST allow grabbing!
        Assert.False(ParkourScanner.ShouldPreserveTangentialRun(-wallN, alongWall * 3.0f, wallN, Vector3.UnitY),
            "Pushing inward into the wall face must allow intentional ledge/wall grab.");

        // 2. Contextual Vault Classification (Maldonado et al.):
        Assert.Equal(VaultKind.Safety, ParkourScanner.ClassifyVault(0.90f, 0.45f, approachSpeed: 2.3f, approachAngleDeg: 5f, freeHands: 2, earlyJumpPressed: false));
        Assert.Equal(VaultKind.Speed, ParkourScanner.ClassifyVault(0.95f, 0.45f, approachSpeed: 5.0f, approachAngleDeg: 8f, freeHands: 2, earlyJumpPressed: false));
        Assert.Equal(VaultKind.Kong, ParkourScanner.ClassifyVault(0.95f, 1.15f, approachSpeed: 5.2f, approachAngleDeg: 5f, freeHands: 2, earlyJumpPressed: false));
        Assert.Equal(VaultKind.Lazy, ParkourScanner.ClassifyVault(0.90f, 0.50f, approachSpeed: 4.0f, approachAngleDeg: 48f, freeHands: 2, earlyJumpPressed: false));
        Assert.Equal(VaultKind.Dash, ParkourScanner.ClassifyVault(0.90f, 0.45f, approachSpeed: 5.4f, approachAngleDeg: 4f, freeHands: 2, earlyJumpPressed: true));

        // 3. Vault Kinematics:
        //    Speed Vault: single hand locked, strong lateral roll (>45°), feet clearing obstacle height!
        var speedMid = ParametricVaultModel.Evaluate(new ParametricVaultInput
        {
            Kind = VaultKind.Speed, Phase = 0.48f, ObstacleHeight = 0.95f, ObstacleDepth = 0.45f, EntrySpeed = 5.2f, Mirror = 1f
        });
        Assert.True(speedMid.LeftHandLocked && !speedMid.RightHandLocked, "Speed vault must pivot on ONE planted hand.");
        Assert.True(MathF.Abs(speedMid.TrunkRollRad) > 45f * deg, $"Speed vault must bank sideways >45 deg (got {speedMid.TrunkRollRad / deg:0.0}).");
        Assert.True(speedMid.RightFootChar.Y > 0.95f, "Scissoring legs must clear above obstacle height.");

        //    Kong Vault: BOTH hands locked symmetrically during push-through, knees tucking between wide hands!
        var kongMid = ParametricVaultModel.Evaluate(new ParametricVaultInput
        {
            Kind = VaultKind.Kong, Phase = 0.55f, ObstacleHeight = 0.95f, ObstacleDepth = 1.15f, EntrySpeed = 5.5f, Mirror = 1f
        });
        Assert.True(kongMid.LeftHandLocked && kongMid.RightHandLocked, "Kong vault must lock BOTH hands symmetrically.");
        Assert.True(kongMid.LeftHandChar.X > kongMid.LeftFootChar.X && kongMid.RightHandChar.X < kongMid.RightFootChar.X,
            "Kong vault feet must pass cleanly BETWEEN the two planted hands!");

        //    Dash Vault: feet shoot forward FIRST before hands lock behind hips!
        var dashEarly = ParametricVaultModel.Evaluate(new ParametricVaultInput
        {
            Kind = VaultKind.Dash, Phase = 0.30f, ObstacleHeight = 0.90f, ObstacleDepth = 0.45f, EntrySpeed = 5.5f, Mirror = 1f
        });
        var dashLate = ParametricVaultModel.Evaluate(new ParametricVaultInput
        {
            Kind = VaultKind.Dash, Phase = 0.62f, ObstacleHeight = 0.90f, ObstacleDepth = 0.45f, EntrySpeed = 5.5f, Mirror = 1f
        });
        Assert.False(dashEarly.LeftHandLocked || dashEarly.RightHandLocked, "Dash vault flies feet-first BEFORE hands touch.");
        Assert.True(dashEarly.LeftFootChar.Z > 0.45f, "Dash vault must shoot feet far forward over the rail.");
        Assert.True(dashLate.LeftHandLocked && dashLate.RightHandLocked && dashLate.LeftHandChar.Z < 0f,
            "Dash vault hands must lock BEHIND the hips late for clearance push.");

        // 4. Horizontal Wall-Run: wall-side hand trails on wall plane, torso banks away from wall!
        var wallHoriz = ParametricWallParkourModel.Evaluate(new ParametricWallParkourInput
        {
            Kind = WallParkourKind.HorizontalRun, Phase = 0.25f, WallSide = 1f, WallDistance = 0.56f, WallSpeed = 5.5f, WallHold = 1f
        });
        Assert.True(wallHoriz.RightHandOnWall && !wallHoriz.LeftHandOnWall, "Wall on RIGHT must trail the RIGHT hand along the wall.");
        Assert.True(wallHoriz.RightHandChar.X < -0.45f, $"Trailing right hand must reach the right wall plane (got X={wallHoriz.RightHandChar.X:0.00}).");
        Assert.True(wallHoriz.TrunkRollRad > 18f * deg, "Torso must bank away from the right wall to press feet into the wall friction cone.");

        // 5. Vertical Wall Scramble (Lawson 2015): high-reaching scramble hands & wall-planted feet!
        var wallScram = ParametricWallParkourModel.Evaluate(new ParametricWallParkourInput
        {
            Kind = WallParkourKind.VerticalScramble, Phase = 0.25f, WallSide = 1f, WallDistance = 0.56f, WallSpeed = 4.0f, WallHold = 1f
        });
        Assert.True(wallScram.RightHandChar.Y > wallScram.HipPosChar.Y + 0.70f || wallScram.LeftHandChar.Y > wallScram.HipPosChar.Y + 0.70f,
            "Vertical wall scramble must reach arms high up the wall probing for a lip.");
        Assert.True(wallScram.LeftFootOnWall || wallScram.RightFootOnWall, "At least one foot must drive against the vertical wall face.");

        // 6. Tic-Tac Wall Kick-Off: wall-side kick foot plants on wall while opposite lead leg drives up & away!
        var ticTac = ParametricWallParkourModel.Evaluate(new ParametricWallParkourInput
        {
            Kind = WallParkourKind.TicTacKick, Phase = 0.78f, WallSide = 1f, WallDistance = 0.56f, WallSpeed = 5.0f, WallHold = 1f
        });
        Assert.True(ticTac.RightFootOnWall && !ticTac.LeftFootOnWall, "Tic-Tac off right wall must push with right foot while left leg drives away.");
        Assert.True(ticTac.RightAnklePitchRad > 14f * deg, "Kick-off ankle must plantarflex explosively off the wall.");
        Assert.True(ticTac.LeftFootChar.Y > ticTac.RightFootChar.Y + 0.15f, "Opposite lead knee must drive upward during Tic-Tac kick.");
    }

    [Fact]
    public void Parkour5BCD_PoleSwings_Truss8ContactForceGrip_SlipFlail_AndObliqueImpactTrauma()
    {
        const float deg = MathF.PI / 180f;

        // --- Stage 5B: Pole Swinging, Laché & Vertical Pole Whip ---
        var barSwing = ParametricPoleSwingModel.Evaluate(new ParametricPoleSwingInput
        {
            Kind = PoleActionKind.HorizontalSwing, SwingAngleRad = 0.72f, AngularVelRad = 3.8f, PoleSide = 1f
        });
        Assert.True(barSwing.LeftHandLocked && barSwing.RightHandLocked, "Overhead bar laché must lock BOTH hands on the bar.");
        Assert.True(barSwing.LeftFootChar.Z > barSwing.HipPosChar.Z + 0.15f, "Forward upswing hollow kip must drive legs forward ahead of hips.");

        var whip = ParametricPoleSwingModel.Evaluate(new ParametricPoleSwingInput
        {
            Kind = PoleActionKind.VerticalCornerWhip, AngularVelRad = 8.5f, PoleSide = 1f
        });
        Assert.True(whip.LeftHandLocked && !whip.RightHandLocked, "Vertical corner whip around LEFT pole must lock ONLY the left arm.");
        Assert.True(MathF.Abs(whip.TrunkRollRad) > 40f * deg, "High-speed corner whip must bank body outward >40 deg under centrifugal pull.");

        // --- Stage 5C: 8-Contact Truss Crawling w/ Explicit Elbows & Knees + External-Force Grip + Dynamic Shock Catch ---
        var trussCrawl = ParametricTrussAndFlailModel.Evaluate(new ParametricTrussFlailInput
        {
            Mode = TrussAnimMode.TrussInteriorCrawl, Phase = 0.25f
        });
        Assert.True(trussCrawl.UseExplicitElbowsAndKnees, "Truss-interior crawling must explicitly position elbows & knees on girder chords.");
        Assert.True(trussCrawl.HipPosChar.Y < 0.45f, "Truss-interior crawl must stay low-profile (<0.45m pelvis) to thread inside girders.");

        var sloth = ParametricTrussAndFlailModel.Evaluate(new ParametricTrussFlailInput
        {
            Mode = TrussAnimMode.UnderBeamSloth, Phase = 0.25f
        });
        Assert.True(sloth.LeftKneeChar.Y > sloth.HipPosChar.Y + 0.45f, "Under-beam sloth traverse must hook knees high over the overhead chord.");

        // External force grip capacity: adding proximal knee braces boosts capacity AND lowers forearm load share!
        var handsOnly = new ScrambleStateComponent
        {
            HandL = new ScrambleHold { Valid = true, Kind = HoldKind.WrapBar },
            HandR = new ScrambleHold { Valid = true, Kind = HoldKind.WrapBar },
            GripStamina = 1.0f,
        };
        var withKnees = handsOnly;
        withKnees.KneeL = new ScrambleHold { Valid = true, Kind = HoldKind.ProximalBrace };
        withKnees.KneeR = new ScrambleHold { Valid = true, Kind = HoldKind.ProximalBrace };
        float capHands = GripStabilitySolver.ComputeTotalCapacity(in handsOnly, 75f, 9.81f, 1f, 1f, 1f, 1f, out float shareHands);
        float capKnees = GripStabilitySolver.ComputeTotalCapacity(in withKnees, 75f, 9.81f, 1f, 1f, 1f, 1f, out float shareKnees);
        Assert.True(capKnees > capHands * 1.45f && shareKnees < shareHands * 0.65f,
            "Proximal knee hooks inside a truss must dramatically increase total hold capacity and offload forearm fatigue.");

        // Extreme external force (3G blast/ship thrust) MUST peel off a limb!
        GripStabilitySolver.StepExternalForceGrip(
            ref handsOnly, new Vector3(0f, -75f * 9.81f, -75f * 9.81f * 2.5f), Quaternion.Identity,
            75f, 9.81f, 1f, 1f, 1f, 1f, 0.05f, out int peeled);
        Assert.True(peeled >= 0 && handsOnly.LoadRatio > 1.02f, "External force exceeding grip ceiling must progressively peel a contact!");

        // Dynamic Catch Shock Load (Leuthäusser / UIAA):
        var gentleCatch = GripStabilitySolver.EvaluateDynamicCatchShock(dropSpeed: 1.8f, 75f, 9.81f, HoldKind.WrapBar, 2, 0.9f, skillSavePassed: false);
        var hardSaveCatch = GripStabilitySolver.EvaluateDynamicCatchShock(dropSpeed: 3.5f, 75f, 9.81f, HoldKind.WrapBar, 2, 0.9f, skillSavePassed: true);
        var impossibleCatch = GripStabilitySolver.EvaluateDynamicCatchShock(dropSpeed: 6.2f, 75f, 9.81f, HoldKind.WrapBar, 2, 0.9f, skillSavePassed: true);
        Assert.True(gentleCatch.Caught && gentleCatch.HandStrainDamage < 1f, "Short 1.8 m/s slip onto a bar must catch cleanly.");
        Assert.True(hardSaveCatch.Caught && hardSaveCatch.HandStrainDamage > 2f, "3.5 m/s shock save should succeed with skill check while causing minor strain.");
        Assert.True(!impossibleCatch.Caught && impossibleCatch.ImpossibleToHold, "6.2 m/s free-fall must be physically impossible for bare hands to arrest statically.");

        // --- Stage 5D: Oblique Impact Trauma & Ragdoll Failure Gate ---
        // 1. Shallow glancing wall scrape (<25°, low v_n) -> deflects cleanly with ZERO ragdoll!
        var graze = ParkourImpactTrauma.Evaluate(new ObliqueImpactInput
        {
            RelativeVelocity = new Vector3(-1.2f, 0f, 5.5f), SurfaceNormal = Vector3.UnitX, Up = Vector3.UnitY, SurfaceHardness = 1f
        });
        Assert.Equal(ImpactOutcome.GlancingDeflect, graze.Outcome);
        Assert.False(graze.TriggersRagdoll);

        // 2. Steep high-speed wall slam (6.8 m/s head-on) -> thoracic trauma + immediate ragdoll!
        var slam = ParkourImpactTrauma.Evaluate(new ObliqueImpactInput
        {
            RelativeVelocity = new Vector3(-6.8f, 0f, 0.5f), SurfaceNormal = Vector3.UnitX, Up = Vector3.UnitY, SurfaceHardness = 1f
        });
        Assert.Equal(ImpactOutcome.TraumaRagdoll, slam.Outcome);
        Assert.True(slam.TriggersRagdoll && slam.WoundDamage >= 12f);

        // 3. Botched vault shin clip -> forward trip angular torque + ragdoll!
        var trip = ParkourImpactTrauma.Evaluate(new ObliqueImpactInput
        {
            RelativeVelocity = new Vector3(0f, -0.4f, 5.0f), SurfaceNormal = -Vector3.UnitZ, Up = Vector3.UnitY, ShinClipObstacle = true, SurfaceHardness = 1f
        });
        Assert.Equal(ImpactOutcome.TripRagdoll, trip.Outcome);
        Assert.True(trip.TriggersRagdoll && trip.AngularSpinRadPerSec.Length() > 4f);

        // 4. Parkour Roll (42% GRF dispersion) saves an 11.8 m/s drop that breaks legs & ragdolls unrolled!
        var unrolledDrop = ParkourImpactTrauma.Evaluate(new ObliqueImpactInput
        {
            RelativeVelocity = new Vector3(0f, -11.8f, 2.0f), SurfaceNormal = Vector3.UnitY, Up = Vector3.UnitY, FeetFirstPrepared = true, ActiveParkourRoll = false, SurfaceHardness = 1f
        });
        var rolledDrop = ParkourImpactTrauma.Evaluate(new ObliqueImpactInput
        {
            RelativeVelocity = new Vector3(0f, -11.8f, 3.5f), SurfaceNormal = Vector3.UnitY, Up = Vector3.UnitY, FeetFirstPrepared = true, ActiveParkourRoll = true, SurfaceHardness = 1f
        });
        Assert.True(unrolledDrop.TriggersRagdoll && unrolledDrop.BothLegs && unrolledDrop.WoundDamage > 10f, "Unrolled 11.8 m/s drop must injure legs & ragdoll.");
        Assert.False(rolledDrop.TriggersRagdoll, "Auto-Roll / Parkour Roll must attenuate 11.8 m/s drop safely below ragdoll fracture limit!");
    }

    [Fact]
    public void MgsvCrawlAdsAndBarrelRoll_AndProceduralClamberAndClimb_SolveProperly()
    {
        const float deg = MathF.PI / 180f;
        Vector3 lSh = new(0.18f, 0.25f, 0.25f), rSh = new(-0.18f, 0.25f, 0.25f);
        Vector3 lHp = new(0.12f, 0.17f, -0.15f), rHp = new(-0.12f, 0.17f, -0.15f);

        // 1. MGSV Crawl ADS: 0° = Prone, ~90° = 50/50 side-lying, 180° = Supine (via SpineRollRad so head NEVER swaps with feet!)
        var adsFwd = ParametricCrawlModel.Evaluate(new ParametricCrawlInput { Aiming = true, AimYawRad = 0f, SupineBlend = 0f, HasLeftLeg = true, HasRightLeg = true }, lSh, rSh, lHp, rHp);
        var adsSide = ParametricCrawlModel.Evaluate(new ParametricCrawlInput { Aiming = true, AimYawRad = 90f * deg, SupineBlend = 0.5f, HasLeftLeg = true, HasRightLeg = true }, lSh, rSh, lHp, rHp);
        var adsBack = ParametricCrawlModel.Evaluate(new ParametricCrawlInput { Aiming = true, AimYawRad = 175f * deg, SupineBlend = 1.0f, HasLeftLeg = true, HasRightLeg = true }, lSh, rSh, lHp, rHp);
        Assert.True(MathF.Abs(adsFwd.SpineRollRad) < 10f * deg, "Forward ADS crawl must stay flat Prone.");
        Assert.True(MathF.Abs(MathF.Abs(adsSide.SpineRollRad) - 90f * deg) < 12f * deg, "Side ADS crawl must blend 50/50 onto side (~90 deg longitudinal spine roll).");
        Assert.True(MathF.Abs(MathF.Abs(adsBack.SpineRollRad) - 180f * deg) < 12f * deg, "Rear ADS crawl must roll all the way to Supine (~180 deg longitudinal spine roll).");
        Assert.True(adsBack.TrunkPitchRad > 55f * deg && adsBack.LeftLeg.EndEffector.Z < -0.55f && adsBack.RightLeg.EndEffector.Z < -0.55f,
            "Head must stay at +Z and legs must remain anchored behind at -Z during ADS rotation.");
        // Uncrossed anatomical legs across the entire 0° prone -> 90° side -> 180° supine ADS sweep:
        Assert.True(adsFwd.LeftLeg.EndEffector.X > 0.10f && adsFwd.RightLeg.EndEffector.X < -0.10f,
            "Prone ADS (0 deg) must keep Left leg at +X and Right leg at -X (uncrossed).");
        Assert.True(adsBack.LeftLeg.EndEffector.X < -0.10f && adsBack.RightLeg.EndEffector.X > 0.10f,
            "Supine ADS (180 deg rolled) must rotate Left leg to -X and Right leg to +X matching the rolled pelvis (zero crossing!).");
        Assert.True(adsSide.LeftLeg.MidJoint.Y > adsSide.RightLeg.MidJoint.Y + 0.04f,
            "Left-aiming 50/50 side ADS (+90 deg roll) must keep the upper Left leg cleanly above the lower Right leg (zero crossing!).");

        // 2. MGSV Lateral Barrel Roll: 180° flips Prone -> Supine; 360° completes a full lateral roll AND rotates limbs WITH the body (zero crossing!)
        var rollHalfEnd = ParametricCrawlModel.Evaluate(new ParametricCrawlInput { BarrelRolling = true, BarrelRollPhase = 1f, BarrelRollDir = 1f, BarrelStartSupine = 0f, BarrelEndSupine = 1f, HasLeftLeg = true, HasRightLeg = true }, lSh, rSh, lHp, rHp);
        var rollFullMid = ParametricCrawlModel.Evaluate(new ParametricCrawlInput { BarrelRolling = true, BarrelRollPhase = 0.5f, BarrelRollDir = 1f, BarrelStartSupine = 0f, BarrelEndSupine = 0f, HasLeftLeg = true, HasRightLeg = true }, lSh, rSh, lHp, rHp);
        Assert.True(MathF.Abs(MathF.Abs(rollHalfEnd.SpineRollRad) - 180f * deg) < 8f * deg, "180 deg barrel roll must finish on opposite face (Supine).");
        Assert.True(MathF.Abs(MathF.Abs(rollFullMid.SpineRollRad) - 180f * deg) < 8f * deg, "360 deg barrel roll must pass cleanly through 180 deg at midpoint.");
        Assert.True(rollFullMid.LeftArm.EndEffector.X < 0f && rollFullMid.RightArm.EndEffector.X > 0f,
            "At 180 deg inverted roll, hands must rotate WITH the rolled torso instead of crossing inside the chest!");
        Assert.True(rollFullMid.LeftLeg.EndEffector.X < 0f && rollFullMid.RightLeg.EndEffector.X > 0f,
            "At 180 deg inverted roll, feet must rotate WITH the rolled hips instead of crossing!");

        // 3. Procedural Ledge Clamber & Live 3D Exterior Climb (alternating hands + wall-foot shuffle, zero 'Hand of God' floating!):
        var hang = ParametricClamberAndClimbModel.Evaluate(new ParametricClamberInput { Mode = ClamberAnimMode.LedgeHang, LedgeHeight = 1.92f, WallDistance = 0.34f, ShimmySpeed = 1.0f, Progress = 0.12f });
        Assert.True(hang.LeftHandChar.Y > hang.HipPosChar.Y + 0.70f && hang.RightHandChar.Y > hang.HipPosChar.Y + 0.70f,
            "LedgeHang must pin hands overhead on the ledge lip.");
        Assert.True(hang.LeftHandLocked != hang.RightHandLocked, "LedgeHang shimmy must alternate hands out-of-phase (one planted, one stepping).");

        var clamberMid = ParametricClamberAndClimbModel.Evaluate(new ParametricClamberInput { Mode = ClamberAnimMode.LedgeClimb, Progress = 0.55f, LedgeHeight = 1.92f, WallDistance = 0.34f });
        Assert.True(clamberMid.TrunkPitchRad + clamberMid.SpinePitchRad > 32f * deg, "LedgeClamber top-out must pitch torso athletically forward over the lip (without horizontal frog-squat).");
        Assert.True(clamberMid.LeftHandLocked || clamberMid.RightHandLocked, "At least one supporting hand must stay pressed onto the ledge top during alternating mantle.");

        Vector3 liveHL = new(0.28f, 1.48f, 0.36f);
        Vector3 liveHR = new(-0.26f, 1.56f, 0.36f);
        Vector3 liveFL = new(0.18f, 0.42f, 0.34f);
        Vector3 liveFR = new(-0.18f, 0.34f, 0.34f);
        var extClimb = ParametricClamberAndClimbModel.Evaluate(new ParametricClamberInput
        {
            Mode = ClamberAnimMode.ExteriorClimb, HasLiveHolds = true,
            HasHandL = true, HasHandR = true, HasFootL = true, HasFootR = true,
            LiveHandLChar = liveHL, LiveHandRChar = liveHR, LiveFootLChar = liveFL, LiveFootRChar = liveFR,
        });
        Assert.True(Vector3.Distance(extClimb.LeftHandChar, liveHL) < 0.05f && Vector3.Distance(extClimb.RightFootChar, liveFR) < 0.05f,
            "ExteriorClimb / Scramble must solve limbs directly onto the live 3D ScrambleHold world targets!");
    }

    [Fact]
    public void MgsvTppController_FrontLoadedHardTurns_NeverRunsBackwards_AndCentrifugalLeanTurning()
    {
        var cfg = ProceduralMotionConfigComponent.Default;
        var move = new CombatMovementComponent
        {
            VelocityFacing = true,
            Grounded = true,
            WalkSpeed = 2.2f,
            RunSpeed = 5.5f,
            FacingTurnRate = 720f,
            Gravity = 18f,
            Weight = 1f,
            Grip = 2f,
            Yaw = 0f, // Facing +Z
        };
        Vector3 up = Vector3.UnitY;
        Vector3 hVel = Vector3.UnitZ * 2.0f; // Walking forward along +Z (below sprint Pivot180 speed)
        var intent = new MovementIntent { Move = new Vector2(0f, -1f) };
        Vector3 wishBack = -Vector3.UnitZ; // Full 180° reversal!

        // 1. Hard Turn (>105° from facing): front-loaded TPP snap turn finishes >80% within 0.16s and NEVER runs backwards!
        float minForwardDot = float.MaxValue;
        for (int i = 0; i < 10; i++) // 10 * 0.016s = 0.16s
        {
            Vector3 fwd = CombatMovementSystem.Forward(up, move.Yaw);
            Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up));
            CombatMovementSystem.StepMgsvGroundMove(ref move, intent, wishBack, up, fwd, right, move.WalkSpeed, 0.016f, aiming: false, 0f, ref hVel, cfg);
            float spd = hVel.Length();
            if (spd > 0.35f)
            {
                Vector3 newFwd = CombatMovementSystem.Forward(up, move.Yaw);
                // After initial old-momentum braking, velocity must NOT accelerate backwards behind newFwd!
                if (i >= 5) minForwardDot = MathF.Min(minForwardDot, Vector3.Dot(hVel / spd, newFwd));
            }
        }
        float remainingAngleDeg = MathF.Abs(LaneMath.WrapAngle(CombatMovementSystem.YawOf(up, wishBack) - move.Yaw)) * (180f / MathF.PI);
        Assert.True(remainingAngleDeg < 35f, $"TPP front-loaded hard turn should complete >80% within 0.16s (remaining={remainingAngleDeg:0.0} deg).");
        Assert.True(minForwardDot >= 0.4f, $"Unlocked MGSV movement must never run backwards during a 180° reversal (minDot={minForwardDot:0.00}).");

        // 2. Soft Wide Turn vs Tight Circle Centrifugal Lean Turning (Chapters 5 & 6 of xU3H7QOvzq0):
        //    a) Wide gentle curve (~0.8 rad/s < LeanTurnMinCurvature 1.9 rad/s) stays neutral & full speed!
        move.LocoAction = LocomotionAction.None;
        move.LocoActionTime = 0f;
        move.Yaw = 0f;
        move.LeanTurnIntensity = 0f;
        hVel = Vector3.UnitZ * 5.5f;
        float wideAngle = 0f;
        for (int i = 0; i < 40; i++)
        {
            wideAngle += 0.8f * 0.016f;
            Vector3 wish = CombatMovementSystem.Forward(up, wideAngle);
            Vector3 fwd = CombatMovementSystem.Forward(up, move.Yaw);
            Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up));
            CombatMovementSystem.StepMgsvGroundMove(ref move, new MovementIntent { Move = Vector2.UnitY }, wish, up, fwd, right, move.RunSpeed, 0.016f, aiming: false, 0f, ref hVel, cfg);
        }
        Assert.True(move.LeanTurnIntensity < 0.05f, $"Wide gentle turn must stay neutral in TPP (LeanTurn={move.LeanTurnIntensity:0.00}).");
        Assert.True(hVel.Length() > 5.2f, $"Wide turn must retain full sprint speed (got {hVel.Length():0.00} m/s).");

        //    b) Tight circle (~5.5 rad/s >> LeanTurnMinCurvature) engages centrifugal lean-turning & drops speed!
        float tightAngle = wideAngle;
        for (int i = 0; i < 45; i++)
        {
            tightAngle += 5.5f * 0.016f;
            Vector3 wish = CombatMovementSystem.Forward(up, tightAngle);
            Vector3 fwd = CombatMovementSystem.Forward(up, move.Yaw);
            Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up));
            CombatMovementSystem.StepMgsvGroundMove(ref move, new MovementIntent { Move = Vector2.UnitY }, wish, up, fwd, right, move.RunSpeed, 0.016f, aiming: false, 0f, ref hVel, cfg);
        }
        Assert.True(move.LeanTurnIntensity > 0.35f, $"Tight circle must engage MGSV centrifugal lean-turning (got {move.LeanTurnIntensity:0.00}).");
        Assert.True(hVel.Length() < 4.95f, $"Tight centrifugal lean-turn must reduce sprint speed (got {hVel.Length():0.00} m/s).");
    }

    [Fact]
    public void WholeBodyFootPivot_PlantsOutsideFootOnHardCuts_OrbitsBody_AndPushesOffCleanly()
    {
        const float deg = MathF.PI / 180f;
        var cfg = ProceduralMotionConfigComponent.Default;
        Vector3 up = Vector3.UnitY;

        // 1. 90° Athletic Sidestep Cut LEFT at sprint (+Z -> +X): MUST enter FootPivot and plant the OUTSIDE (Right, Mirror = -1) foot!
        var moveCut = new CombatMovementComponent
        {
            VelocityFacing = true, Grounded = true, WalkSpeed = 2.2f, RunSpeed = 5.5f,
            FacingTurnRate = 720f, Gravity = 18f, Weight = 1f, Grip = 2f, Yaw = 0f,
        };
        Vector3 hVelCut = Vector3.UnitZ * 4.8f;
        Vector3 wishLeft = Vector3.UnitX; // 90° LEFT cut!
        CombatMovementSystem.StepMgsvGroundMove(ref moveCut, new MovementIntent { Move = Vector2.UnitX }, wishLeft, up, Vector3.UnitZ, -Vector3.UnitX, moveCut.RunSpeed, 0.016f, aiming: false, 0f, ref hVelCut, cfg);
        Assert.Equal(LocomotionAction.FootPivot, moveCut.LocoAction);
        Assert.Equal(-1f, moveCut.LocoActionMirror); // Right (outside) foot planted!
        Assert.True(moveCut.LocoPivotAngleRad > 70f * deg, "Left cut must capture positive left turn angle.");

        // 2. Parametric FootPivot Kinematics (Left cut on Right outside foot):
        //    Phase A (plant): pivot foot locks, body orbits over it, torso banks INWARD toward +X (negative Z-roll), swing leg lifts!
        var plantSample = ParametricBrakePivotModel.Evaluate(new ParametricBrakePivotInput
        {
            Action = LocomotionAction.FootPivot, Phase = 0.30f, EntrySpeed = 4.8f,
            Mirror = -1f, TurnAngleRad = 90f * deg, Crouch = 0f,
        });
        Assert.True(plantSample.Active && plantSample.PivotFootLocked, "Pivot foot must lock to the floor during plant.");
        Assert.True(plantSample.PivotBodyOrbitWeight > 0.7f, "Whole body must orbit around the world-locked pivot foot.");
        Assert.True(plantSample.TrunkRollRad < -8f * deg, $"Left cut must bank torso inward toward +X (got {plantSample.TrunkRollRad / deg:0.0} deg).");
        Assert.True(plantSample.LeftFootChar.Y > plantSample.RightFootChar.Y + 0.06f, "Free inside (Left) swing leg must lift while pivoting on Right foot.");

        //    Phase B (triple-extension push-off): locked Right pivot foot extends BEHIND hips with positive plantarflexion while Left swing leg drives ahead!
        var pushSample = ParametricBrakePivotModel.Evaluate(new ParametricBrakePivotInput
        {
            Action = LocomotionAction.FootPivot, Phase = 0.72f, EntrySpeed = 4.8f,
            Mirror = -1f, TurnAngleRad = 90f * deg, Crouch = 0f,
        });
        Assert.True(pushSample.PivotFootLocked, "Pivot foot must stay locked through push-off extension.");
        Assert.True(pushSample.RightFootChar.Z < -0.10f && pushSample.RightAnklePitchRad > 12f * deg,
            $"Planted pivot foot must extend behind hips with toe push-off plantarflexion (Z={pushSample.RightFootChar.Z:0.00}, ankle={pushSample.RightAnklePitchRad / deg:0.0} deg).");
        Assert.True(pushSample.LeftFootChar.Z > pushSample.RightFootChar.Z + 0.30f, "Free swing leg must drive forward ahead of the pushing pivot foot.");

        // 3. Standing / slow 180° reversal triggers FootPivot on the inside ball-of-foot post and finishes facing the new heading!
        var moveStand = new CombatMovementComponent
        {
            VelocityFacing = true, Grounded = true, WalkSpeed = 2.2f, RunSpeed = 5.5f,
            FacingTurnRate = 720f, Gravity = 18f, Weight = 1f, Grip = 2f, Yaw = 0f,
        };
        Vector3 hVelStand = Vector3.Zero;
        Vector3 wishBackLeft = Vector3.Normalize(new Vector3(0.15f, 0f, -1f));
        CombatMovementSystem.StepMgsvGroundMove(ref moveStand, new MovementIntent { Move = -Vector2.UnitY }, wishBackLeft, up, Vector3.UnitZ, -Vector3.UnitX, moveStand.WalkSpeed, 0.016f, aiming: false, 0f, ref hVelStand, cfg);
        Assert.Equal(LocomotionAction.FootPivot, moveStand.LocoAction);
        Assert.Equal(1f, moveStand.LocoActionMirror); // Left (inside) ball-of-foot post!
    }

    [Fact]
    public void CircularWasdMashing_TurnsSmoothlyWithLeanTurning_NeverStutterBrakes_AndPivotUsesAccelTilt()
    {
        var cfg = ProceduralMotionConfigComponent.Default;
        Vector3 up = Vector3.UnitY;

        // 1. Rapid circular WASD mashing (W -> D -> S -> A repeated every 8 ticks = 90° snaps every 0.13s!):
        //    Must carve smoothly via MGSV centrifugal lean-turning without braking to a halt or stutter-looping FootPivot!
        var move = new CombatMovementComponent
        {
            VelocityFacing = true, Grounded = true, WalkSpeed = 2.2f, RunSpeed = 5.5f,
            FacingTurnRate = 720f, Gravity = 18f, Weight = 1f, Grip = 2f, Yaw = 0f,
        };
        Vector3 hVel = Vector3.UnitZ * 4.8f;
        Vector3[] ring = [Vector3.UnitZ, Vector3.UnitX, -Vector3.UnitZ, -Vector3.UnitX]; // W -> A -> S -> D circular!
        int pivotEntries = 0;
        LocomotionAction prevAction = LocomotionAction.None;
        float minSpeedAfterSettle = float.MaxValue;

        for (int i = 0; i < 120; i++) // 1.92 seconds of continuous circular WASD mashing!
        {
            Vector3 wish = ring[(i / 8) % 4];
            Vector3 fwd = CombatMovementSystem.Forward(up, move.Yaw);
            Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, up));
            CombatMovementSystem.StepMgsvGroundMove(ref move, new MovementIntent { Move = Vector2.UnitY, Run = true }, wish, up, fwd, right, move.RunSpeed, 0.016f, aiming: false, 0f, ref hVel, cfg);
            if (move.LocoAction is LocomotionAction.FootPivot or LocomotionAction.Pivot180 or LocomotionAction.BrakeStop && prevAction == LocomotionAction.None)
                pivotEntries++;
            prevAction = move.LocoAction;
            if (i >= 35) minSpeedAfterSettle = MathF.Min(minSpeedAfterSettle, hVel.Length());
        }

        Assert.True(pivotEntries <= 2, $"Circular WASD mashing must NOT stutter-loop into repeated pivots/brakes (entries={pivotEntries}).");
        Assert.True(minSpeedAfterSettle > 2.4f, $"Circular WASD mashing must maintain smooth turning speed without braking to a halt (minSpeed={minSpeedAfterSettle:0.00} m/s).");

        // 2. FootPivot acceleration tilt axis aligns directly with live character-space acceleration (P_foot -> P_com tilt)!
        var tiltSample = ParametricBrakePivotModel.Evaluate(new ParametricBrakePivotInput
        {
            Action = LocomotionAction.FootPivot, Phase = 0.30f, EntrySpeed = 4.5f,
            Mirror = -1f, TurnAngleRad = MathF.PI * 0.5f,
            AccelChar = new Vector3(10f, 0f, 4f), Gravity = 18f,
        });
        Assert.True(tiltSample.PivotTiltAxisChar.X > 0.25f && tiltSample.PivotTiltAxisChar.Z > 0.05f && tiltSample.PivotTiltAxisChar.Y > 0.80f,
            $"Foot->CoM pivot tilt axis must lean directly along live acceleration (got {tiltSample.PivotTiltAxisChar}).");
    }

    [Fact]
    public void MovementTheory_AsymmetricHalfKneelCrouch_LadderCrawlTwoStageDrop_AndFastBackwardGetUp()
    {
        const float deg = MathF.PI / 180f;

        // 1. Image-1 Asymmetric Half-Kneel Crouch & Forward Butt-Raise:
        //    Idle crouch staggers front Left foot ahead (+0.24) and rear Right foot back on toes (-0.32, +26° plantarflexion);
        //    Crouch-walking raises butt higher and hunches slightly further forward!
        Vector3 crouchL = ParametricGaitModel.EvaluateFootOffset(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, 1f, 0f, 0.4f, 0.1f, 0f, 0f, 0f, crouch: 1f);
        Vector3 crouchR = ParametricGaitModel.EvaluateFootOffset(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, -1f, 0f, 0.4f, 0.1f, 0f, 0f, 0f, crouch: 1f);
        Assert.True(crouchL.Z > 0.18f && crouchR.Z < -0.25f, $"Idle crouch must stagger into asymmetric half-kneel (L.Z={crouchL.Z:0.00}, R.Z={crouchR.Z:0.00}).");

        var crouchIdle = ParametricGaitModel.Evaluate(new ParametricGaitInput { Speed = 0f, StrideAmount = 0f, Crouch = 1f, GaitWeight = 1f });
        var crouchWalk = ParametricGaitModel.Evaluate(new ParametricGaitInput { Speed = 1.4f, StrideAmount = 1f, Crouch = 1f, GaitWeight = 1f });
        var crouchJog = ParametricGaitModel.Evaluate(new ParametricGaitInput { Speed = 3.85f, StrideAmount = 1f, Crouch = 1f, GaitWeight = 1f });
        Assert.True(crouchIdle.RightAnklePitch > 20f * deg, "Rear tucked half-kneel foot must rest on toes.");
        Assert.True(crouchWalk.PelvisDropY > crouchIdle.PelvisDropY + 0.04f, "Walk-crouch must lift slightly off idle half-kneel while staying low.");
        Assert.True(crouchJog.PelvisDropY > crouchWalk.PelvisDropY + 0.06f && crouchJog.SpinePitch > crouchIdle.SpinePitch + 4f * deg,
            "Jog-crouch (crouch-run) must raise hips higher than walk-crouch while hunching spine flatter forward.");

        // 2. Image-2 Low Straight-Line Ladder Crawl + Two-Stage Prone Settle + Context Head-Down Hide:
        Vector3 lSh = new(0.18f, 0.25f, 0.25f), rSh = new(-0.18f, 0.25f, 0.25f);
        Vector3 lHp = new(0.12f, 0.17f, -0.15f), rHp = new(-0.12f, 0.17f, -0.15f);
        var crawlActive = ParametricCrawlModel.Evaluate(new ParametricCrawlInput { Phase = 0.25f, StrideAmount = 1f, HasLeftLeg = true, HasRightLeg = true, SettleBlend = 0f, HeadDownBlend = 0f }, lSh, rSh, lHp, rHp);
        var crawlSettled = ParametricCrawlModel.Evaluate(new ParametricCrawlInput { Phase = 0f, StrideAmount = 0f, HasLeftLeg = true, HasRightLeg = true, SettleBlend = 1f, HeadDownBlend = 0f }, lSh, rSh, lHp, rHp);
        var crawlHide = ParametricCrawlModel.Evaluate(new ParametricCrawlInput { Phase = 0f, StrideAmount = 0f, HasLeftLeg = true, HasRightLeg = true, SettleBlend = 1f, HeadDownBlend = 1f }, lSh, rSh, lHp, rHp);

        Assert.True(crawlActive.TrunkPitchRad > 80f * deg && MathF.Abs(crawlActive.NeckPitchRad) < 22f * deg,
            $"Active ladder crawl must keep head & spine nearly a straight horizontal line (trunk={crawlActive.TrunkPitchRad / deg:0.0}, neck={crawlActive.NeckPitchRad / deg:0.0}).");
        Assert.True(MathF.Abs(crawlActive.LeftArm.MidJoint.X) < 0.22f, "Ladder-crawl arms must tuck underneath the slightly lifted chest.");
        Assert.True(crawlSettled.HipHeight < crawlActive.HipHeight - 0.06f, "Stopping prone must drop hips flat from active crawl lift.");
        Assert.True(crawlHide.NeckPitchRad > crawlSettled.NeckPitchRad + 12f * deg, "ProneHide context toggle must press head flat down.");

        // 3. Fast Backward Prone Get-Up: pushes CoM backward ABOVE already-planted legs (saving time vs forward drag!)
        var backMid = ParametricRightingModel.Evaluate(new ParametricRightingInput
        {
            Transition = PostureTransition.ProneToStand, Phase = 0.34f, Mirror = 1f, EndInCrouch = true, BackGetUp = true, BackTurnSign = 1f
        });
        Assert.True(backMid.Active && backMid.HipPosChar.Z < -0.15f, $"Backward get-up must shift CoM rearward above the legs (Hip.Z={backMid.HipPosChar.Z:0.00}).");
        Assert.True(backMid.LeftLeg.EndGrounded && backMid.RightLeg.EndGrounded, "Both feet must stay planted while CoM moves backward over them.");
    }

    [Fact]
    public void SprintHighKnees_TrueAerialFlightPhase_AndMgsvLowForwardBrakeReversal()
    {
        const float deg = MathF.PI / 180f;

        // 1. Stance duty factor drops below 0.36 at full sprint, creating true double-float flight phases [0.32..0.50) & [0.82..1.00)!
        float walkDuty = ParametricGaitModel.ComputeStanceDuty(runIntensity: 0f);
        float runDuty = ParametricGaitModel.ComputeStanceDuty(runIntensity: 1f);
        Assert.True(walkDuty >= 0.49f && runDuty <= 0.35f, $"Sprint stance duty must drop <0.35 for aerial flight (walk={walkDuty:0.00}, run={runDuty:0.00}).");

        // 2. At mid-flight (phase = 0.41): BOTH feet are off the ground simultaneously (Left lifting off rear toe-off, Right in high-knee drive)
        //    AND pelvis launches UPWARD (+Y) in ballistic SLIP flight!
        var runSample = ParametricGaitModel.Evaluate(new ParametricGaitInput
        {
            Speed = 5.5f, WalkSpeed = 2.2f, RunSpeed = 5.5f, Phase = 0.41f, StrideAmount = 1f, GaitWeight = 1f
        });
        Vector3 leftMidFlight = ParametricGaitModel.EvaluateFootOffset(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, 1f, 0.41f, 0.85f, 0.24f, 1f, 0f, runIntensity: 1f);
        Vector3 rightMidFlight = ParametricGaitModel.EvaluateFootOffset(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, -1f, 0.91f, 0.85f, 0.24f, 1f, 0f, runIntensity: 1f);
        Assert.True(leftMidFlight.Y > 0.08f && rightMidFlight.Y > 0.08f,
            $"BOTH feet must be airborne simultaneously during mid-flight (L.Y={leftMidFlight.Y:0.000}, R.Y={rightMidFlight.Y:0.000}).");
        Assert.True(runSample.PelvisBounceY > 0.02f, $"Pelvis must launch UPWARD into aerial flight at phase 0.41 (got {runSample.PelvisBounceY:0.000}).");
        Assert.True(runSample.PelvisPitch + runSample.SpinePitch + runSample.ChestPitch > 24f * deg, "Full sprint must lean aggressively forward (>24 deg total).");

        // 3. High-knee drive peaks during mid-to-late swing!
        float hkPeak = ParametricGaitModel.EvaluateHighKneeLift(phase: 0.72f, runDuty, runIntensity: 1f, strideAmount: 1f);
        Assert.True(hkPeak > 0.75f, $"Sprint high-knee drive must peak strongly in mid-late swing (got {hkPeak:0.00}).");

        // 4. MGSV GIF F27/F54 Pivot180 braking drops very low while staying hunched forward (never leaning backward!) then launches into high-knee sprint!
        var brakeCoil = ParametricBrakePivotModel.Evaluate(new ParametricBrakePivotInput
        {
            Action = LocomotionAction.Pivot180, Phase = 0.28f, EntrySpeed = 5.5f, Mirror = 1f
        });
        var launchStr = ParametricBrakePivotModel.Evaluate(new ParametricBrakePivotInput
        {
            Action = LocomotionAction.Pivot180, Phase = 0.76f, EntrySpeed = 5.5f, Mirror = 1f
        });
        Assert.True(brakeCoil.HipPosChar.Y < 0.70f && brakeCoil.TrunkPitchRad > 12f * deg,
            $"MGSV sprint brake-reversal must stay low and hunched forward (hipY={brakeCoil.HipPosChar.Y:0.00}, pitch={brakeCoil.TrunkPitchRad / deg:0.0} deg).");
        Assert.True(launchStr.RightFootChar.Y > 0.30f && launchStr.LeftAnklePitchRad > 25f * deg,
            $"Pivot180 launch must drive high knee (+Y) off plantarflexed rear push-off foot (R.Y={launchStr.RightFootChar.Y:0.00}, L.ankle={launchStr.LeftAnklePitchRad / deg:0.0} deg).");
    }

    [Fact]
    public void MgsvGifs_TacticalIdleStagger_SoftKneeWalk_LeaningJog_AndFlatBackCrouchWalk()
    {
        const float deg = MathF.PI / 180f;

        // 1. Tactical Idle Stance (sheet_idle_jog F33/F44): staggered ready feet, soft bent knees, relaxed bent elbows
        Vector3 idleL = ParametricGaitModel.EvaluateFootOffset(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, 1f, 0f, 0.4f, 0.1f, 0f, 0f, 0f, crouch: 0f);
        Vector3 idleR = ParametricGaitModel.EvaluateFootOffset(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, -1f, 0f, 0.4f, 0.1f, 0f, 0f, 0f, crouch: 0f);
        var idle = ParametricGaitModel.Evaluate(new ParametricGaitInput { Speed = 0f, StrideAmount = 0f, Crouch = 0f, GaitWeight = 1f });
        Assert.True(idleL.Z > 0.06f && idleR.Z < -0.06f, "Tactical idle must stagger feet slightly instead of rigid attention.");
        Assert.True(idle.PelvisDropY < -0.03f && idle.LeftArm.ElbowFlexRad > 24f * deg, "Tactical idle must keep soft bent knees & relaxed combat-ready elbows.");

        // 2. Grounded Predatory Walk (sheet_walk_full.png): soft-knee lowered CoM, ~13-15° visible tactical slouch (~22-24° raw pitch), generous stride (>= 1.80x)
        var walk = ParametricGaitModel.Evaluate(new ParametricGaitInput { Speed = 2.0f, WalkSpeed = 2.2f, RunSpeed = 5.5f, Phase = 0.25f, StrideAmount = 1f, GaitWeight = 1f });
        float walkLean = walk.PelvisPitch + walk.SpinePitch + walk.ChestPitch;
        Assert.True(walk.PelvisDropY < -0.055f, $"Tactical walk must maintain soft bent knees throughout stride (drop={walk.PelvisDropY:0.000}).");
        Assert.True(walkLean > 12f * deg && walkLean < 27f * deg, $"Tactical walk must maintain ~22-24 deg raw pitch (got {walkLean / deg:0.0}).");
        Assert.True(walk.StrideScale >= 1.80f, $"Walk stride must match sheet_walk_full length (got {walk.StrideScale:0.00}x).");

        // 3. Athletic Leaning Jog (sheet_idle_jog.png): ~34-40° raw pitch (~26° visible) & rhythmic jog stride (>= 2.20x)
        var jog = ParametricGaitModel.Evaluate(new ParametricGaitInput { Speed = 3.9f, WalkSpeed = 2.2f, RunSpeed = 5.5f, Phase = 0.25f, StrideAmount = 1f, GaitWeight = 1f });
        float jogLean = jog.PelvisPitch + jog.SpinePitch + jog.ChestPitch;
        Assert.True(jogLean > 28f * deg && jogLean < 44f * deg, $"Athletic jog must lean forward ~36 deg raw pitch (got {jogLean / deg:0.0}).");
        Assert.True(jog.StrideScale >= 2.20f, $"Jog stride must match sheet_idle_jog span (got {jog.StrideScale:0.00}x).");

        // 4. Distinct Walk Crouch (slow stealth creep) vs Jog Crouch (fast MGSV panther crouch-run, cycle_crouch_run F24-F62)!
        var crouchIdle = ParametricGaitModel.Evaluate(new ParametricGaitInput { Speed = 0f, StrideAmount = 0f, Crouch = 1f, GaitWeight = 1f });
        var walkCrouch = ParametricGaitModel.Evaluate(new ParametricGaitInput { Speed = 1.2f, StrideAmount = 1f, Crouch = 1f, GaitWeight = 1f, Phase = 0.25f });
        var jogCrouch = ParametricGaitModel.Evaluate(new ParametricGaitInput { Speed = 3.85f, StrideAmount = 1f, Crouch = 1f, GaitWeight = 1f, Phase = 0.25f });
        float jogCrouchLean = jogCrouch.PelvisPitch + jogCrouch.SpinePitch + jogCrouch.ChestPitch;
        Assert.True(walkCrouch.PelvisDropY < jogCrouch.PelvisDropY - 0.06f, "Walk Crouch must stay noticeably lower than Jog Crouch.");
        Assert.True(jogCrouch.PelvisDropY > crouchIdle.PelvisDropY + 0.10f, "Jog Crouch must raise hips well above idle half-kneel for fast strides.");
        Assert.True(jogCrouchLean > 80f * deg, $"Jog Crouch must hunch back nearly flat horizontal (got {jogCrouchLean / deg:0.0} deg).");
        Assert.True(jogCrouch.StrideScale > walkCrouch.StrideScale + 0.35f, $"Jog Crouch must take noticeably wider strides than Walk Crouch (walk={walkCrouch.StrideScale:0.00}, jog={jogCrouch.StrideScale:0.00}).");
        Assert.True(jogCrouch.LeftArm.UpperDir.Z < -0.25f && jogCrouch.LeftArm.ElbowFlexRad > 70f * deg && walkCrouch.LeftArm.ElbowFlexRad < 62f * deg,
            $"Jog Crouch must pump tighter bent arms than Walk Crouch (jogElb={jogCrouch.LeftArm.ElbowFlexRad / deg:0.0}, walkElb={walkCrouch.LeftArm.ElbowFlexRad / deg:0.0}).");

        // 5. Distinct Walk Crawl (ultra-low belly-hugging stealth creep) vs Fast Crawl (lifted MGSV tabletop ladder crawl)!
        Vector3 lSh = new(0.18f, 0.25f, 0.25f), rSh = new(-0.18f, 0.25f, 0.25f);
        Vector3 lHp = new(0.12f, 0.17f, -0.15f), rHp = new(-0.12f, 0.17f, -0.15f);
        var walkCrawl = ParametricCrawlModel.Evaluate(new ParametricCrawlInput { Phase = 0.25f, StrideAmount = 1f, HasLeftLeg = true, HasRightLeg = true, SlowCrawlBlend = 1f }, lSh, rSh, lHp, rHp);
        var fastCrawl = ParametricCrawlModel.Evaluate(new ParametricCrawlInput { Phase = 0.25f, StrideAmount = 1f, HasLeftLeg = true, HasRightLeg = true, SlowCrawlBlend = 0f }, lSh, rSh, lHp, rHp);
        Assert.True(walkCrawl.HipHeight < fastCrawl.HipHeight - 0.08f, $"Walk Crawl must hug the deck much lower than Fast Crawl (walk={walkCrawl.HipHeight:0.00}, fast={fastCrawl.HipHeight:0.00}).");
        Assert.True(MathF.Abs(walkCrawl.LeftArm.MidJoint.X) > MathF.Abs(fastCrawl.LeftArm.MidJoint.X) + 0.04f,
            "Walk Crawl must spread elbows wider flat on ground while Fast Crawl tucks them under lifted chest.");
        Assert.True(MathF.Abs(walkCrawl.LeftLeg.MidJoint.X) > MathF.Abs(fastCrawl.LeftLeg.MidJoint.X) + 0.04f,
            "Walk Crawl must use wide low frog-drag knees vs Fast Crawl's compact under-hip knee drive.");
    }

    [Fact]
    public void MantleSideSwingLegHook_AndSneakDiveSlideToCrouchBolt_MatchReferenceGifs()
    {
        const float deg = MathF.PI / 180f;

        // 1. Tactical Wall Mantle (mantle_zoom F8-F9): Left leg swings WIDE (+X > 0.28 m) & high onto ledge lip while leaning over supporting right arm,
        //    AND locks hands directly to live ledge lip height (e.g. 1.05 m waist crate instead of floating at 1.85 m)!
        var mantleHook = ParametricClamberAndClimbModel.Evaluate(new ParametricClamberInput
        {
            Mode = ClamberAnimMode.LedgeClimb, Progress = 0.50f, LedgeHeight = 1.85f, WallDistance = 0.34f
        });
        var lowCrateMantle = ParametricClamberAndClimbModel.Evaluate(new ParametricClamberInput
        {
            Mode = ClamberAnimMode.LedgeClimb, Progress = 0.20f, LedgeHeight = 1.05f, WallDistance = 0.34f,
            HasLiveLipLocal = true, LiveLipLocalY = 0.90f, LiveLipLocalZ = 0.34f
        });
        Assert.True(mantleHook.LeftFootChar.X > 0.22f, $"Mantle leg hook must swing cleanly outward onto ledge lip (L.X={mantleHook.LeftFootChar.X:0.00}).");
        Assert.True(mantleHook.TrunkRollRad < -8f * deg && mantleHook.RightHandLocked,
            "Mantle must lean over the supporting Right hand while swinging Left leg up.");
        Assert.True(lowCrateMantle.RightHandChar.Y < 1.10f,
            $"Mantle hands must lock to real live crate lip (~0.90 m), never floating high above it (got {lowCrateMantle.RightHandChar.Y:0.00}).");

        // Verify 100% smooth continuity (zero 1-frame foot teleports), hips clear above hooked foot,
        // and BOTH left hook leg & right trail leg cleanly clearing the ledge lip!
        float Smooth(float x) { x = Math.Clamp(x, 0f, 1f); return x * x * (3f - 2f * x); }
        var lcfg = new LedgeProbeConfigComponent();
        ParametricClamberSample prevM = default;
        float maxFootLJump = 0f, maxFootRJump = 0f, maxFootLX = 0f;
        for (int i = 0; i <= 50; i++)
        {
            float u = i / 50f;
            float liveY = 1.85f * (1f - Smooth(u / lcfg.RiseEnd));
            float liveZ = 0.34f - 0.79f * Smooth((u - lcfg.OverStart) / (1f - lcfg.OverStart));
            var curM = ParametricClamberAndClimbModel.Evaluate(new ParametricClamberInput
            {
                Mode = ClamberAnimMode.LedgeClimb, Progress = u, LedgeHeight = 1.85f, WallDistance = 0.34f,
                HasLiveLipLocal = true, LiveLipLocalY = liveY, LiveLipLocalZ = liveZ
            });
            if (i > 0)
            {
                maxFootLJump = MathF.Max(maxFootLJump, (curM.LeftFootChar - prevM.LeftFootChar).Length());
                maxFootRJump = MathF.Max(maxFootRJump, (curM.RightFootChar - prevM.RightFootChar).Length());
            }
            maxFootLX = MathF.Max(maxFootLX, curM.LeftFootChar.X);
            if (u >= 0.48f)
                Assert.True(curM.HipPosChar.Y > curM.LeftFootChar.Y, $"Hips must stay above hooked left foot at u={u:0.00} (hip={curM.HipPosChar.Y:0.00}, footL={curM.LeftFootChar.Y:0.00}).");
            if (i == 37) // u = 0.74: peak trail right leg step-over!
                Assert.True(curM.RightFootChar.Y >= MathF.Max(0.02f, liveY) + 0.11f + 0.10f,
                    $"Trail right foot must lift cleanly ABOVE ledge lip during step-over (footR.Y={curM.RightFootChar.Y:0.00}, lipY={liveY:0.00}).");
            prevM = curM;
        }
        Assert.True(maxFootLJump < 0.15f && maxFootRJump < 0.15f, $"Mantle leg curves must be smooth with zero teleports (maxL={maxFootLJump:0.00}, maxR={maxFootRJump:0.00}).");
        Assert.True(maxFootLX > 0.25f, $"Left mantle leg must swing visibly outward onto ledge top (maxX={maxFootLX:0.00}).");

        // 2. Sneak-to-Dive Launch & Flat Horizontal Scissored Superman Flight (slide_zoom F3-F4):
        var diveCrouchStart = ParametricDiveModel.Evaluate(new ParametricDiveInput { Phase = 0.02f, Speed = 5.0f, FromCrouch = true });
        var diveMidFly = ParametricDiveModel.Evaluate(new ParametricDiveInput { Phase = 0.34f, Speed = 5.5f, FromCrouch = true });
        Assert.True(diveCrouchStart.HipPosChar.Y < 0.56f, "Diving out of crouch-sneak must launch low without popping upright.");
        Assert.True(diveMidFly.HipPosChar.Y < 0.54f && diveMidFly.LeftFootChar.Z < -0.82f,
            $"Dolphin dive flight must stay flat/horizontal with streamlined trailing legs (hipY={diveMidFly.HipPosChar.Y:0.00}, footZ={diveMidFly.LeftFootChar.Z:0.00}).");
        Assert.True(MathF.Abs(diveMidFly.LeftFootChar.Y - diveMidFly.RightFootChar.Y) > 0.12f, "Airborne dolphin dive legs must scissor naturally.");

        // 3. Late Dive-Slide Chains Straight into Runner's-Blocks Get-Up (slide_zoom F49->F59!):
        var cfg = ProceduralMotionConfigComponent.Default;
        var mv = new CombatMovementComponent
        {
            VelocityFacing = true, Grounded = true, WalkSpeed = 2.2f, RunSpeed = 5.5f, FacingTurnRate = 720f,
            LocoAction = LocomotionAction.DolphinDive, LocoActionTime = 0.48f, LocoActionDuration = 0.62f,
            LocoActionDir = Vector3.UnitZ, LocoActionSpeed = 5.5f
        };
        Vector3 hVel = Vector3.UnitZ * 2.5f;
        CombatMovementSystem.StepMgsvGroundMove(ref mv, new MovementIntent { Move = Vector2.UnitY, Run = true, Duck = true },
            Vector3.UnitZ, Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitX, 5.5f, 0.016f, aiming: false, 0f, ref hVel, cfg);
        Assert.Equal(LocomotionAction.None, mv.LocoAction);
        Assert.Equal(PostureTransition.ProneToStand, mv.PostureTransition);
        Assert.True(mv.PostureEndInCrouch && mv.PosturePhase >= 0.25f,
            "Late dive slide + Sprint/Forward must chain straight into runner's-blocks crouch-bolt without pausing!");
    }

    [Fact]
    public void IdleCrouchReference_AndProne50PercentHemisphereBackwardCrawl()
    {
        const float deg = MathF.PI / 180f;

        // 1. Reference Idle Crouch Silhouette (media_1798732001643_2b375338.png):
        //    - Deep half-kneel pelvis drop (~-0.43 m) & ~60° chest-over-thigh lean (real +22° pelvis flexion + 22° spine + 16° chest)
        //    - Left arm (front-leg side) hangs STRAIGHT DOWN beside front knee/shin (ZERO zombie forward reach!)
        //    - Right arm (rear-leg side) pulls BACKWARD behind ribs (UpperDir.Z < -0.60) with forearm angling down-forward by hip
        //    - Front Left foot planted forward (+0.25 m), Rear Right foot tucked back (-0.41 m) up on toes (+35°)
        var idleCrouch = ParametricGaitModel.Evaluate(new ParametricGaitInput
        {
            Speed = 0f, WalkSpeed = 2.2f, RunSpeed = 5.5f,
            Phase = 0f, StrideAmount = 0f, Crouch = 1f, GaitWeight = 1f
        });
        float totalLean = idleCrouch.PelvisPitch + idleCrouch.SpinePitch + idleCrouch.ChestPitch;
        Assert.True(idleCrouch.PelvisDropY <= -0.42f, $"Idle crouch must drop pelvis deeply (got {idleCrouch.PelvisDropY:0.000}).");
        Assert.True(totalLean > 70f * deg && totalLean < 85f * deg, $"Idle crouch must sum ~78 deg pelvis+spine+chest (~52 deg real hips->chest over thigh, got {totalLean / deg:0.0} deg).");
        Assert.True(idleCrouch.LeftArm.UpperDir.Y < -0.92f && idleCrouch.LeftArm.UpperDir.Z <= 0.05f,
            $"Left upper arm must hang/tuck straight down beside front knee, never reach forward (got {idleCrouch.LeftArm.UpperDir}).");
        Assert.True(idleCrouch.LeftArm.ForearmDir.Y < -0.82f,
            $"Left forearm must hang low beside front shin, never zombie-horizontal (got {idleCrouch.LeftArm.ForearmDir}).");
        Assert.True(idleCrouch.RightArm.UpperDir.Z < -0.75f,
            $"Right upper arm must pull clearly BACKWARD behind ribs (got {idleCrouch.RightArm.UpperDir}).");
        Assert.True(idleCrouch.RightArm.ForearmDir.Y < -0.90f && idleCrouch.RightArm.ForearmDir.Z > 0.15f,
            $"Right forearm must angle down-and-slightly-forward resting hand by right thigh/hip (got {idleCrouch.RightArm.ForearmDir}).");

        Vector3 frontFoot = ParametricGaitModel.EvaluateFootOffset(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, 1f, 0f, 0.5f, 0.1f, 0f, 0f, 0f, crouch: 1f);
        Vector3 rearFoot = ParametricGaitModel.EvaluateFootOffset(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, -1f, 0f, 0.5f, 0.1f, 0f, 0f, 0f, crouch: 1f);
        Assert.True(frontFoot.Z >= 0.22f && rearFoot.Z <= -0.34f,
            $"Idle half-kneel must stagger front foot >=+0.22m and rear foot <=-0.34m so rear knee drops near deck (L={frontFoot.Z:0.00}, R={rearFoot.Z:0.00}).");
        Assert.True(idleCrouch.RightAnklePitch > 55f * deg, $"Rear foot must stand vertically up on toes >55 deg (got {idleCrouch.RightAnklePitch / deg:0.0} deg).");

        // 2. 50/50 Hemisphere Prone Backward Crawl (StepFacingAndTilt):
        //    - Moving straight backward (-Z) while facing +Z (Yaw=0) MUST NOT spin the head toward -Z!
        var mvBack = new CombatMovementComponent
        {
            VelocityFacing = true, Grounded = true, Mode = MovementMode.Crawl, CrawlHeld = true,
            Yaw = 0f, FacingMinSpeed = 0.05f, FacingTurnRate = 720f
        };
        for (int i = 0; i < 60; i++)
            CombatMovementSystem.StepFacingAndTilt(ref mvBack, -Vector3.UnitZ * 1.0f, Vector3.UnitY, 1f / 60f);
        Assert.True(MathF.Abs(mvBack.Yaw) < 5f * deg,
            $"Crawling straight backwards must keep head facing forward (Yaw~0), never spinning 180 deg (got {mvBack.Yaw / deg:0.0} deg).");

        //    - Moving diagonally backward-left (30° past -Z, inside rear 50% hemisphere): LEGS steer to align with travel (-travelDir),
        //      so Yaw turns gently (~-30° -> head points opposite travel, legs lead backward) instead of spinning +150°!
        var mvBackDiag = new CombatMovementComponent
        {
            VelocityFacing = true, Grounded = true, Mode = MovementMode.Crawl, CrawlHeld = true,
            Yaw = 0f, FacingMinSpeed = 0.05f, FacingTurnRate = 720f
        };
        Vector3 backDiagVel = Vector3.Normalize(new Vector3(0.5f, 0f, -0.866f)) * 1.0f; // rear hemisphere!
        for (int i = 0; i < 90; i++)
            CombatMovementSystem.StepFacingAndTilt(ref mvBackDiag, backDiagVel, Vector3.UnitY, 1f / 60f);
        Vector3 facingAfterBackDiag = CombatMovementSystem.Forward(Vector3.UnitY, mvBackDiag.Yaw);
        Assert.True(Vector3.Dot(facingAfterBackDiag, Vector3.Normalize(backDiagVel)) < -0.95f,
            $"Rear 50% hemisphere diagonal crawl must align LEGS (-Forward) with travel direction (dot={Vector3.Dot(facingAfterBackDiag, Vector3.Normalize(backDiagVel)):0.00}).");

        //    - Moving diagonally forward-left (+30° from +Z, inside front 50% hemisphere): HEAD steers to align with travel!
        var mvFwdDiag = new CombatMovementComponent
        {
            VelocityFacing = true, Grounded = true, Mode = MovementMode.Crawl, CrawlHeld = true,
            Yaw = 0f, FacingMinSpeed = 0.05f, FacingTurnRate = 720f
        };
        Vector3 fwdDiagVel = Vector3.Normalize(new Vector3(0.5f, 0f, 0.866f)) * 1.0f; // front hemisphere!
        for (int i = 0; i < 90; i++)
            CombatMovementSystem.StepFacingAndTilt(ref mvFwdDiag, fwdDiagVel, Vector3.UnitY, 1f / 60f);
        Vector3 facingAfterFwdDiag = CombatMovementSystem.Forward(Vector3.UnitY, mvFwdDiag.Yaw);
        Assert.True(Vector3.Dot(facingAfterFwdDiag, Vector3.Normalize(fwdDiagVel)) > 0.95f,
            $"Front 50% hemisphere diagonal crawl must align HEAD (+Forward) with travel direction (dot={Vector3.Dot(facingAfterFwdDiag, Vector3.Normalize(fwdDiagVel)):0.00}).");
    }
}
