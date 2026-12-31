using System.Numerics;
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

        string[] expectedSuites = ["WeaponHandling", "CombatCycles", "AirCycles", "SwimCycles", "AnimCycles", "AnimRefs"];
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
}
