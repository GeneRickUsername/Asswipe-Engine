using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Animation;
using Asswipe.Shared.Prototypes.Combat;
using Xunit;

namespace Asswipe.ServerTests;

[Collection("Core")]
public class WeaponHandlingAndSlingTests
{
    private static SlingBodyCapsule[] DefaultBodyCapsules() =>
    [
        new(new Vector3(0f, 1.00f, 0f), new Vector3(0f, 1.40f, 0f), 0.165f),           // Torso
        new(new Vector3(+0.18f, 1.44f, 0f), new Vector3(-0.18f, 1.44f, 0f), 0.105f),   // Shoulders
        new(new Vector3(0f, 1.50f, 0f), new Vector3(0f, 1.76f, 0f), 0.115f),           // Neck + Head
    ];

    [Fact]
    public void SlingGeometry_ResolvesExplicitM16SwivelsAndGenericFallback()
    {
        var m16 = new WeaponDefinitionPrototype { ID = "M16" };
        m16.Sockets.Add(new WeaponSocketDefinition { Name = "Grip", Kind = WeaponSocketKind.Grip, Position = new(-0.012f, -0.022f, -0.056f) });
        m16.Sockets.Add(new WeaponSocketDefinition { Name = "Handguard", Kind = WeaponSocketKind.SupportHand, Position = new(0.011f, 0.0525f, 0.225f) });
        m16.Sockets.Add(new WeaponSocketDefinition { Name = "Muzzle", Kind = WeaponSocketKind.Muzzle, Position = new(0f, 0.072f, 0.546f) });
        m16.Sockets.Add(new WeaponSocketDefinition { Name = "SlingFront", Kind = WeaponSocketKind.SlingFront, Position = new(0f, 0.037f, 0.437f) });
        m16.Sockets.Add(new WeaponSocketDefinition { Name = "SlingRear", Kind = WeaponSocketKind.SlingRear, Position = new(0f, -0.034f, -0.245f) });

        var gM16 = WeaponHandlingGeometry.Resolve(m16);
        Assert.True(gM16.HasTwoPointSling);
        Assert.Equal(new Vector3(0f, 0.037f, 0.437f), gM16.SlingFrontLocal);
        Assert.Equal(new Vector3(0f, -0.034f, -0.245f), gM16.SlingRearLocal);

        // Generic long gun with NO explicit SlingFront/SlingRear sockets still derives valid front & rear swivels!
        var genericRifle = new WeaponDefinitionPrototype { ID = "GenericShotgun" };
        genericRifle.Sockets.Add(new WeaponSocketDefinition { Name = "Grip", Kind = WeaponSocketKind.Grip, Position = new(0f, -0.02f, -0.05f) });
        genericRifle.Sockets.Add(new WeaponSocketDefinition { Name = "Muzzle", Kind = WeaponSocketKind.Muzzle, Position = new(0f, 0.06f, 0.62f) });
        var gGen = WeaponHandlingGeometry.Resolve(genericRifle);
        Assert.True(gGen.HasTwoPointSling);
        Assert.True(gGen.SlingFrontLocal.Z > 0.35f, "Generic front swivel should sit near muzzle/forend");
        Assert.True(gGen.SlingRearLocal.Z < -0.15f, "Generic rear swivel should sit near buttstock");
    }

    [Fact]
    public void DynamicTwoPointSling_PinsSwivelsAndClearsTorsoAndHeadAcrossAllTopologies()
    {
        var capsules = DefaultBodyCapsules();
        var geom = WeaponHandlingGeometry.M16Default;
        Vector3 torso = new(0f, 1.24f, 0f);
        Vector3 headTop = new(0f, 1.76f, 0f);

        (WeaponCarryPosture Posture, WeaponHandlingAction Action, float Phase)[] cases =
        [
            (WeaponCarryPosture.Ads, WeaponHandlingAction.None, 0f),
            (WeaponCarryPosture.LowReady, WeaponHandlingAction.None, 0f),
            (WeaponCarryPosture.HighReady, WeaponHandlingAction.None, 0f),
            (WeaponCarryPosture.PatrolSlingHang, WeaponHandlingAction.None, 0f),
            (WeaponCarryPosture.BackSlingCarry, WeaponHandlingAction.None, 0f),
            (WeaponCarryPosture.ShoulderSlingCarry, WeaponHandlingAction.None, 0f),
            (WeaponCarryPosture.PatrolSlingHang, WeaponHandlingAction.DonSlingLoopThrow, 0.20f),
            (WeaponCarryPosture.PatrolSlingHang, WeaponHandlingAction.DonSlingLoopThrow, 0.45f),
        ];

        foreach (var (posture, action, phase) in cases)
        {
            var sample = ParametricWeaponHandlingModel.Evaluate(new ParametricWeaponHandlingInput
            {
                Posture = posture,
                Action = action,
                ActionPhase = phase,
                Geometry = geom,
                HasSling = true,
                HipY = 0.96f,
                HipX = 0.105f,
                FootY = 0.12f,
            });
            Vector3 frontSw = sample.WeaponPosChar + Vector3.Transform(geom.SlingFrontLocal, sample.WeaponRotChar);
            Vector3 rearSw = sample.WeaponPosChar + Vector3.Transform(geom.SlingRearLocal, sample.WeaponRotChar);

            var sling = new WeaponSlingState();
            WeaponSlingModel.Step(ref sling, 1f / 60f, frontSw, rearSw, sample.SlingTopology, sample.SlingLoopOpen, sample.SlingSlack, capsules, torso, headTop, snapToEquilibrium: true);

            Assert.True(Vector3.Distance(sling.Nodes![0], frontSw) < 1e-4f, $"Front swivel drifted on {posture}/{action}");
            Assert.True(Vector3.Distance(sling.Nodes![WeaponSlingModel.NodeCount - 1], rearSw) < 1e-4f, $"Rear swivel drifted on {posture}/{action}");

            float clearance = WeaponSlingModel.MinBodyClearance(sling.Nodes, capsules);
            Assert.True(clearance >= -0.003f, $"Sling clipped body on {posture}/{action}@{phase:0.00}: clearance={clearance:0.000}m");
        }
    }

    [Fact]
    public void ParametricWeaponHandling_ProducesDistinctAdsLowReadyHighReadyAndLoopThrow()
    {
        var geom = WeaponHandlingGeometry.M16Default;
        ParametricWeaponHandlingSample Eval(WeaponCarryPosture p, WeaponHandlingAction a = WeaponHandlingAction.None, float ph = 0f) =>
            ParametricWeaponHandlingModel.Evaluate(new ParametricWeaponHandlingInput
            {
                Posture = p, Action = a, ActionPhase = ph, Geometry = geom, HasSling = true, HipY = 0.96f, HipX = 0.105f, FootY = 0.12f
            });

        var ads = Eval(WeaponCarryPosture.Ads);
        var low = Eval(WeaponCarryPosture.LowReady);
        var high = Eval(WeaponCarryPosture.HighReady);
        var patrol = Eval(WeaponCarryPosture.PatrolSlingHang);
        var back = Eval(WeaponCarryPosture.BackSlingCarry);

        Vector3 adsDir = Vector3.Transform(Vector3.UnitZ, ads.WeaponRotChar);
        Vector3 lowDir = Vector3.Transform(Vector3.UnitZ, low.WeaponRotChar);
        Vector3 highDir = Vector3.Transform(Vector3.UnitZ, high.WeaponRotChar);

        // ADS aims level forward; LowReady pitches muzzle down; HighReady pitches muzzle up!
        Assert.True(MathF.Abs(adsDir.Y) < 0.08f && adsDir.Z > 0.95f);
        Assert.True(lowDir.Y < -0.35f, $"LowReady muzzle must depress downward, got Y={lowDir.Y:0.00}");
        Assert.True(highDir.Y > +0.45f, $"HighReady muzzle must angle upward, got Y={highDir.Y:0.00}");

        // Patrol hang sits in front of chest (+Z) hands-free; Back sling sits behind back (-Z) hands-free!
        Assert.False(patrol.RightHandOnWeapon);
        Assert.False(back.RightHandOnWeapon);
        Assert.True(patrol.WeaponPosChar.Z > 0.10f);
        Assert.True(back.WeaponPosChar.Z < -0.10f);

        // Loop-throw lifts rifle & swim-through support arm high overhead before settling!
        var donOpen = Eval(WeaponCarryPosture.PatrolSlingHang, WeaponHandlingAction.DonSlingLoopThrow, 0.18f);
        var donSwim = Eval(WeaponCarryPosture.PatrolSlingHang, WeaponHandlingAction.DonSlingLoopThrow, 0.48f);
        Assert.Equal(WeaponSlingTopology.OpenLoopFront, donOpen.SlingTopology);
        Assert.Equal(WeaponSlingTopology.PassingOverHead, donSwim.SlingTopology);
        Assert.True(donSwim.LeftArm.EndTarget.Y > 1.48f, $"Support arm must swim high through overhead loop, got Y={donSwim.LeftArm.EndTarget.Y:0.00}");
    }

    [Fact]
    public void AnimCaptureSuitesYaml_LoadsAllSuitesCleanlyViaPrototypeManager()
    {
        using var core = new Asswipe.Shared.Engine.Core(server: true);
        core.Initialize(Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Prototypes"));

        string[] expectedSuites = ["WeaponHandling", "CombatCycles", "AirCycles", "SwimCycles", "AnimCycles", "AnimRefs", "IdleAndProneVerify", "SwordDrawHolsterVerify"];
        foreach (string id in expectedSuites)
        {
            var suite = core.PrototypeManager.TryIndex<AnimCaptureSuitePrototype>(id);
            Assert.NotNull(suite);
            Assert.Equal(id, suite!.ID);
            Assert.True(suite.WaitFrames >= 2, $"Suite '{id}' must specify valid waitFrames");
            Assert.NotEmpty(suite.Shots);
            foreach (var shot in suite.Shots)
            {
                Assert.False(string.IsNullOrWhiteSpace(shot.Name), $"Shot in '{id}' has empty name");
                Assert.False(string.IsNullOrWhiteSpace(shot.Mode), $"Shot '{shot.Name}' in '{id}' has empty mode");
                Assert.True(shot.Dist > 0.5f, $"Shot '{shot.Name}' in '{id}' has invalid dist={shot.Dist}");
            }
        }
    }

    [Fact]
    public void IdleLeadLeg_MirrorsStandCrouchProneAndSupineCleanly()
    {
        // Stand & Crouch idle foot stagger mirrors cleanly between Left-lead (+1) and Right-lead (-1)
        Vector3 standLL = ParametricGaitModel.EvaluateFootOffset(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, +1f, 0f, 0.4f, 0.11f, 0f, 0f, 0f, crouch: 0f, crouchJog: 0f, idleLeadSign: +1f);
        Vector3 standLR = ParametricGaitModel.EvaluateFootOffset(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, +1f, 0f, 0.4f, 0.11f, 0f, 0f, 0f, crouch: 0f, crouchJog: 0f, idleLeadSign: -1f);
        Assert.True(standLL.Z > 0.08f && standLR.Z < -0.08f, "Stand idle lead foot must mirror with IdleLeadSign");

        Vector3 crouchLL = ParametricGaitModel.EvaluateFootOffset(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, +1f, 0f, 0.4f, 0.11f, 0f, 0f, 0f, crouch: 1f, crouchJog: 0f, idleLeadSign: +1f);
        Vector3 crouchLR = ParametricGaitModel.EvaluateFootOffset(Vector3.Zero, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY, +1f, 0f, 0.4f, 0.11f, 0f, 0f, 0f, crouch: 1f, crouchJog: 0f, idleLeadSign: -1f);
        Assert.True(crouchLL.Z > 0.18f && crouchLR.Z < -0.25f, "Crouch half-kneel lead foot must mirror with IdleLeadSign");

        // Prone face-down idle "chicken leg": lead knee cocks forward/outward beside hip, opposite leg stays relaxed back!
        var shL = new Vector3(0.18f, 0.20f, 0.24f);
        var shR = new Vector3(-0.18f, 0.20f, 0.24f);
        var hpL = new Vector3(0.11f, 0.14f, -0.10f);
        var hpR = new Vector3(-0.11f, 0.14f, -0.10f);
        var proneL = ParametricCrawlModel.Evaluate(new ParametricCrawlInput { StrideAmount = 0f, SettleBlend = 1f, HasLeftLeg = true, HasRightLeg = true, IdleLeadSign = +1f }, shL, shR, hpL, hpR);
        var proneR = ParametricCrawlModel.Evaluate(new ParametricCrawlInput { StrideAmount = 0f, SettleBlend = 1f, HasLeftLeg = true, HasRightLeg = true, IdleLeadSign = -1f }, shL, shR, hpL, hpR);
        Assert.True(proneL.LeftLeg.MidJoint.Z > hpL.Z && MathF.Abs(proneL.LeftLeg.MidJoint.X) > 0.26f, "Left chicken-leg knee should cock forward & outward");
        Assert.True(proneL.RightLeg.MidJoint.Z < hpR.Z - 0.20f, "Trailing leg should rest rearward");
        Assert.True(proneR.RightLeg.MidJoint.Z > hpR.Z && MathF.Abs(proneR.RightLeg.MidJoint.X) > 0.26f, "Right chicken-leg knee should mirror cleanly");

        // Supine face-up idle: flat grounded back (zero crab-bridge!), negative pitch curls head UP, and SupineToStand preserves SpineRoll without flipping!
        var supine = ParametricCrawlModel.Evaluate(new ParametricCrawlInput { StrideAmount = 0f, SupineBlend = 1f, HasLeftLeg = true, HasRightLeg = true, IdleLeadSign = +1f }, shL, shR, hpL, hpR);
        Assert.True(supine.HipHeight <= 0.145f, $"Supine hips must rest grounded, got {supine.HipHeight:0.000}");
        Assert.True(supine.TrunkPitchRad >= 82f * (MathF.PI / 180f), "Supine back must lie flat on ground, not arched up at 66 deg");
        Assert.True(supine.SpinePitchRad < 0f && supine.ChestPitchRad < 0f && supine.NeckPitchRad < 0f, "Negative character-X pitch lifts shoulders/chin UP in supine");

        var supUp0 = ParametricRightingModel.Evaluate(new ParametricRightingInput { Transition = Asswipe.Shared.Components.Movement.PostureTransition.SupineToStand, Phase = 0f, Mirror = 1f });
        var supUp1 = ParametricRightingModel.Evaluate(new ParametricRightingInput { Transition = Asswipe.Shared.Components.Movement.PostureTransition.SupineToStand, Phase = 1f, Mirror = 1f });
        Assert.True(MathF.Abs(supUp0.TrunkLongitudinalRollRad - MathF.PI) < 0.05f && supUp0.TrunkPitchRad > 80f * (MathF.PI / 180f), "SupineToStand K0 must match supine crawl orientation without flipping head/feet");
        Assert.True(MathF.Abs(supUp1.TrunkLongitudinalRollRad) < 0.01f, "SupineToStand K4 finishes cleanly upright facing forward");
    }

    [Fact]
    public void TurnRates_DifferentiateCrouchWalkJogAndRun_AndMgsvGaitCurvesHitTargets()
    {
        var mv = new Asswipe.Shared.Components.Movement.CombatMovementComponent { WalkSpeed = 2.2f, RunSpeed = 7.8f };
        mv.Crouch = 1f;
        float crouchWalk = Asswipe.Shared.Systems.Movement.CombatMovementSystem.ComputeStanceGaitTurnRateDeg(in mv, 1.4f, 1.4f);
        float crouchRun = Asswipe.Shared.Systems.Movement.CombatMovementSystem.ComputeStanceGaitTurnRateDeg(in mv, 3.8f, 3.8f);
        mv.Crouch = 0f;
        float walkTurn = Asswipe.Shared.Systems.Movement.CombatMovementSystem.ComputeStanceGaitTurnRateDeg(in mv, 2.2f, 2.2f);
        float jogTurn = Asswipe.Shared.Systems.Movement.CombatMovementSystem.ComputeStanceGaitTurnRateDeg(in mv, 4.9f, 4.9f);
        float runTurn = Asswipe.Shared.Systems.Movement.CombatMovementSystem.ComputeStanceGaitTurnRateDeg(in mv, 7.8f, 7.8f);

        Assert.True(crouchWalk < 200f, $"Crouch turn should be slow & deliberate, got {crouchWalk:0.0} deg/s");
        Assert.True(crouchWalk < crouchRun && crouchRun < walkTurn && walkTurn < jogTurn,
            $"Expected crouchWalk({crouchWalk:0}) < crouchRun({crouchRun:0}) < walk({walkTurn:0}) < jog({jogTurn:0})");
        Assert.True(runTurn < jogTurn, $"Full sprint ({runTurn:0}) should carve wider/heavier than agile jog ({jogTurn:0})");

        // Verify Jog rear heel-fold lift & Sprint forearm cheek-to-hip drive!
        var jogSample = ParametricGaitModel.Evaluate(new ParametricGaitInput { Speed = 4.9f, WalkSpeed = 2.2f, RunSpeed = 7.8f, Phase = 0.34f, StrideAmount = 1f, GaitWeight = 1f });
        var sprintSample = ParametricGaitModel.Evaluate(new ParametricGaitInput { Speed = 7.8f, WalkSpeed = 2.2f, RunSpeed = 7.8f, Phase = 0.34f, StrideAmount = 1f, GaitWeight = 1f });
        Assert.True(jogSample.StrideHeightScale >= 2.8f, $"Jog heel-fold height scale should reach >= 2.8x, got {jogSample.StrideHeightScale:0.00}");
        Assert.True(sprintSample.StrideHeightScale >= 3.6f, $"Sprint flight height scale should reach >= 3.6x, got {sprintSample.StrideHeightScale:0.00}");
        float peakFrontForearmY = MathF.Max(sprintSample.LeftArm.ForearmDir.Y, sprintSample.RightArm.ForearmDir.Y);
        Assert.True(peakFrontForearmY > 0.28f, $"Sprint front forearm must pump upward toward upper chest/collarbone, got Y={peakFrontForearmY:0.00}");
    }

    [Fact]
    public void RifleSlingAttachment_HasUniqueEntityPrototypeAndOptInHandlingFallback()
    {
        using var core = new Asswipe.Shared.Engine.Core(server: true);
        core.Initialize(Path.Combine(Directory.GetCurrentDirectory(), "Assets", "Prototypes"));

        // 1. RifleSling must resolve unambiguously as the modular WeaponAttachment (kind: Sling), never overwritten by an ArmorPiece!
        var slingProto = core.PrototypeManager.TryGetEntityPrototype("RifleSling");
        Assert.NotNull(slingProto);
        Assert.True(slingProto!.Components.ContainsKey("WeaponAttachment"), "RifleSling must be a modular WeaponAttachment entity");
        Assert.False(slingProto.Components.ContainsKey("ArmorPiece"), "RifleSling must not collide with the back RifleBandolier ArmorPiece");

        var spawned = core.PrototypeManager.SpawnFromPrototype("RifleSling");
        Assert.True(spawned.Has<Asswipe.Shared.Components.Weapons.WeaponAttachmentComponent>());
        var att = spawned.Get<Asswipe.Shared.Components.Weapons.WeaponAttachmentComponent>();
        Assert.Equal(Asswipe.Shared.Components.Weapons.WeaponAttachmentKind.Sling, att.Kind);
        Assert.Equal("Sling", att.Socket);
        Assert.True(att.Fits("M16") && att.Fits("BlueHeavyRifle"), "RifleSling should fit M16 and generic long rifles");

        // 2. Back carrier in GunBeltKit resolves cleanly as RifleBandolier!
        var bandolierProto = core.PrototypeManager.TryGetEntityPrototype("RifleBandolier");
        Assert.NotNull(bandolierProto);
        Assert.True(bandolierProto!.Components.ContainsKey("ArmorPiece"));

        // 3. Without a mounted RifleSling (HasSling = false), bare rifle ADS stays clean and hands-free sling postures fall back to held carry!
        var geom = WeaponHandlingGeometry.M16Default;
        var bareAds = ParametricWeaponHandlingModel.Evaluate(new ParametricWeaponHandlingInput
        {
            Posture = WeaponCarryPosture.Ads, Geometry = geom, HasSling = false, HipY = 0.96f, HipX = 0.105f, FootY = 0.12f
        });
        Assert.True(bareAds.Active && bareAds.RightHandOnWeapon && bareAds.LeftHandOnWeapon);
        Assert.Equal(WeaponSlingTopology.FreeHanging, bareAds.SlingTopology);

        var barePatrol = ParametricWeaponHandlingModel.Evaluate(new ParametricWeaponHandlingInput
        {
            Posture = WeaponCarryPosture.PatrolSlingHang, Geometry = geom, HasSling = false, HipY = 0.96f, HipX = 0.105f, FootY = 0.12f
        });
        Assert.True(barePatrol.RightHandOnWeapon, "Unslinged rifle must never float hands-free in PatrolSlingHang");

        var bareDon = ParametricWeaponHandlingModel.Evaluate(new ParametricWeaponHandlingInput
        {
            Posture = WeaponCarryPosture.PatrolSlingHang, Action = WeaponHandlingAction.DonSlingLoopThrow, ActionPhase = 0.45f,
            Geometry = geom, HasSling = false, HipY = 0.96f, HipX = 0.105f, FootY = 0.12f
        });
        Assert.Equal(WeaponSlingTopology.FreeHanging, bareDon.SlingTopology);
        Assert.True(bareDon.RightHandOnWeapon);
    }
}
