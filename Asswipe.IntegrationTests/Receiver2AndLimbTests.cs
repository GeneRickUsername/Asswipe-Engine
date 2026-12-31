using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Graphics.Weapons;
using Asswipe.Client.Systems.Hands;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class Receiver2AndLimbTests
{
    private static WeaponMechanism SampleSemiAuto() => new()
    {
        Trigger = "Trigger",
        Bolt = "Bolt",
        Handle = "Bolt",
        Hammer = "Hammer",
        DropSafe = true,
        Parts =
        [
            new MechanismPart { Name = "Trigger", Travel = 0.005f, Mass = 0.01f },
            new MechanismPart { Name = "Bolt", Travel = 0.09f, Mass = 0.4f, Spring = 300f, Preload = 30f, Damping = 0.5f },
            new MechanismPart { Name = "Hammer", Travel = 0.02f, Mass = 0.025f, Spring = 1500f, Preload = 15f },
        ],
        Links =
        [
            new MechanismLink { Kind = MechanismLinkKind.Strike, Part = "Hammer", Speed = 1.5f, Needs = "Bolt" },
            new MechanismLink { Kind = MechanismLinkKind.Eject, Part = "Bolt", At = 0.055f },
            new MechanismLink { Kind = MechanismLinkKind.Feed, Part = "Bolt", At = 0.070f },
        ]
    };

    [Fact]
    public void StovepipeClearsOnManualRackAndDoubleFeedRequiresMagRemoval()
    {
        var m = SampleSemiAuto();
        var f = new FirearmComponent { MagazineInserted = true, MagazineRounds = 10, Chamber = ChamberState.Spent };
        var s = MechanismSimulation.NewState(m, in f, 15);
        f.Mechanism = s;

        // 1. Stovepipe wedges bolt at Eject.At; manual rack past Eject.At + 12mm clears it.
        MechanismSimulation.InduceJam(m, ref f, s, JamKind.Stovepipe);
        Assert.Equal(JamKind.Stovepipe, s.Jam);
        var events = new List<MechanismEvent>();
        MechanismSimulation.Run(m, ref f, new MechanismHand(false, 1, 0.088f), 0.05f, events);
        Assert.Equal(JamKind.None, s.Jam);
        Assert.Contains(MechanismEvent.JamCleared, events);

        // 2. DoubleFeed refuses to clear while magazine is still inserted.
        f.Chamber = ChamberState.Spent;
        MechanismSimulation.InduceJam(m, ref f, s, JamKind.DoubleFeed);
        events.Clear();
        MechanismSimulation.Run(m, ref f, new MechanismHand(false, 1, 0.088f), 0.05f, events);
        Assert.Equal(JamKind.DoubleFeed, s.Jam);

        // Dropping the magazine and racking clears the DoubleFeed!
        f.MagazineInserted = false;
        MechanismSimulation.Run(m, ref f, new MechanismHand(false, 1, 0.088f), 0.05f, events);
        Assert.Equal(JamKind.None, s.Jam);
        Assert.Contains(MechanismEvent.JamCleared, events);
    }

    [Fact]
    public void DropSafeBlocksHammerStrikeWhenTriggerNotPulled()
    {
        var m = SampleSemiAuto();
        var f = new FirearmComponent { Chamber = ChamberState.Live };
        var s = MechanismSimulation.NewState(m, in f, 15);
        f.Mechanism = s;
        s.X[2] = 0.015f; // hammer pulled back, trigger released (X[0] = 0)
        var events = new List<MechanismEvent>();
        MechanismSimulation.Run(m, ref f, new MechanismHand(false, -1, 0f), 0.05f, events);
        Assert.DoesNotContain(MechanismEvent.Fired, events);
        Assert.Equal(ChamberState.Live, f.Chamber);
    }

    [Theory]
    [InlineData("Pistol9mm", 0.019f, 0.0099f, 9.0f, true, BulletTipKind.RoundNose)]
    [InlineData("Rifle556", 0.045f, 0.0096f, 5.7f, true, BulletTipKind.Spitzer)]
    [InlineData("Revolver357", 0.033f, 0.0096f, 9.1f, false, BulletTipKind.HollowPoint)]
    public void ParametricCartridgeRevolveBuildsValidMeshesWithUvChannels(
        string id, float caseLen, float caseDia, float bulletMm, bool rimless, BulletTipKind tip)
    {
        var ammo = new AmmoPrototype
        {
            ID = id, CaseLength = caseLen, CaseDiameter = caseDia,
            ProjectileDiameterMm = bulletMm, Rimless = rimless, TipKind = tip
        };
        foreach (var mesh in new[] { CartridgeMeshGenerator.BuildLive(ammo), CartridgeMeshGenerator.BuildCasing(ammo), CartridgeMeshGenerator.BuildBullet(ammo) })
        {
            Assert.True(mesh.Vertices.Length > 20);
            Assert.True(mesh.Indices.Length >= 60 && mesh.Indices.Length % 3 == 0);
            foreach (var v in mesh.Vertices)
            {
                Assert.True(float.IsFinite(v.Position.X + v.Position.Y + v.Position.Z));
                Assert.True(float.IsFinite(v.Normal.X + v.Normal.Y + v.Normal.Z));
                Assert.InRange(v.UV0.X, 0f, 1f);
                Assert.InRange(v.UV0.Y, 0f, 1f);
                Assert.InRange(v.UV1.X, 0f, 1f);
                Assert.InRange(v.UV1.Y, 0f, 1f);
            }
        }
    }

    [Fact]
    public void ProjectileMediumDragMatchesVacuumAirAndWater()
    {
        float v0 = 360f, mass = 0.008f, dia = 9f, cd = 0.3f, dt = 0.01f;
        float vVac = ProjectileMedium.StepSpeed(v0, mass, dia, cd, ProjectileMedium.AirDensity(0f), dt);
        float vAir = ProjectileMedium.StepSpeed(v0, mass, dia, cd, ProjectileMedium.AirDensity(101.325f), dt);
        float vWater = ProjectileMedium.StepSpeed(v0, mass, dia, cd, ProjectileMedium.WaterDensity, dt);

        Assert.Equal(v0, vVac, 3);
        Assert.True(vAir < v0 && vAir > v0 * 0.98f);
        Assert.True(vWater < v0 * 0.55f); // water slows bullets dramatically within 10ms!
    }

    [Fact]
    public void NLimbHandsAndFeetSpillOntoAuxiliaryGraftedLimbs()
    {
        using var world = World.Create();
        var h0 = world.Create(new HandComponent { Left = true });
        var h1 = world.Create(new HandComponent { Left = false });
        var h2 = world.Create(new HandComponent { Left = false }); // surgically grafted 3rd arm
        var f0 = world.Create(new FootComponent { Left = true });
        var f1 = world.Create(new FootComponent { Left = false });
        var f2 = world.Create(new FootComponent { Left = false }); // auxiliary grafted 3rd leg
        var actor = world.Create(
            new HandsComponent { Hands = [h0, h1, h2] },
            new FeetComponent { Feet = [f0, f1, f2] });

        Assert.True(HandsSystem.TryAcquire(actor, LimbUse.HeldItem, out var a, preferIndex: 0));
        Assert.Equal(h0, a);
        Assert.True(HandsSystem.TryAcquire(actor, LimbUse.WeaponSupport, out var b, preferIndex: 1));
        Assert.Equal(h1, b);
        // Both primary arms busy -> spills cleanly onto auxiliary arm [2]!
        Assert.True(HandsSystem.TryAcquire(actor, LimbUse.MechanismDrag, out var c));
        Assert.Equal(h2, c);
        Assert.False(HandsSystem.TryAcquire(actor, LimbUse.WoundClutch, out _));

        HandsSystem.Release(c, LimbUse.MechanismDrag);
        Assert.True(HandsSystem.TryAcquire(actor, LimbUse.WoundClutch, out var d, preferAuxiliary: true));
        Assert.Equal(h2, d);

        // Feet spillover test
        Assert.True(HandsSystem.TryAcquireFoot(actor, LimbUse.Pedal, out var footAux, preferAuxiliary: true));
        Assert.Equal(f2, footAux);
        HandsSystem.ReleaseAllFeet(actor, LimbUse.Pedal);
        Assert.True(HandsSystem.FreeFoot(f2));
    }
}
