using System.Numerics;
using Asswipe.Client.Systems.Combat;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Weapons;
using Silk.NET.Maths;
using Xunit;

namespace Asswipe.IntegrationTests;

public sealed class FactionSystemsTests
{
    [Fact]
    public void EnergyShield_AbsorbsLightHits_ResetsDelay_AndRecharges()
    {
        var shield = new EnergyShieldComponent { MaxShield = 110f, RechargeDelay = 4f, BrokenRechargeDelay = 6.5f, RechargeRate = 25f };
        var hit = new DamageInput { BaseDamage = 30f, VelocityMps = 800f, MassKg = 0.008f };

        EnergyShieldSystem.ResolveHit(ref shield, ref hit, Vector3D<double>.Zero, Vector3.UnitZ, out float absorbed, out bool full, out bool broke);
        Assert.True(full);
        Assert.False(broke);
        Assert.Equal(30f, absorbed, 3);
        Assert.Equal(80f, shield.CurrentShield, 3);
        Assert.Equal(4f, shield.RechargeTimer, 3);

        // Waiting 2 s does not recharge yet; taking another hit resets delay back to 4 s (Halo suppression rule).
        EnergyShieldSystem.TickShield(ref shield, 2f);
        Assert.Equal(80f, shield.CurrentShield, 3);
        var graze = new DamageInput { BaseDamage = 10f, VelocityMps = 700f, MassKg = 0.004f };
        EnergyShieldSystem.ResolveHit(ref shield, ref graze, Vector3D<double>.Zero, Vector3.UnitZ, out _, out full, out broke);
        Assert.True(full);
        Assert.Equal(70f, shield.CurrentShield, 3);
        Assert.Equal(4f, shield.RechargeTimer, 3);

        // After 4 s delay + 2 s recharge (50 pts), shield refills to max 110.
        EnergyShieldSystem.TickShield(ref shield, 4f);
        EnergyShieldSystem.TickShield(ref shield, 2f);
        Assert.Equal(110f, shield.CurrentShield, 3);
    }

    [Fact]
    public void EnergyShield_OverkillHeavyRound_BreaksAndBleedsThrough()
    {
        var shield = new EnergyShieldComponent { MaxShield = 80f, RechargeDelay = 4f, BrokenRechargeDelay = 6.5f, RechargeRate = 25f };
        var heavy50 = new DamageInput { BaseDamage = 120f, VelocityMps = 900f, MassKg = 0.045f };

        EnergyShieldSystem.ResolveHit(ref shield, ref heavy50, Vector3D<double>.Zero, Vector3.UnitZ, out float absorbed, out bool full, out bool broke);
        Assert.False(full);
        Assert.True(broke);
        Assert.True(shield.Broken);
        Assert.Equal(0f, shield.CurrentShield, 3);
        Assert.Equal(80f, absorbed, 3);
        Assert.Equal(6.5f, shield.RechargeTimer, 3);
        // Remaining 40 / 120 = 1/3 damage bleeds straight into armor/flesh
        Assert.Equal(40f, heavy50.BaseDamage, 2);
        Assert.True(heavy50.VelocityMps > 500f && heavy50.VelocityMps < 530f);
    }

    [Fact]
    public void ArmorHarness_MirrorBoneAndPose_AreSymmetricAndRightHanded()
    {
        Assert.Equal("UpperArm.R", ArmorHarnessAuthoring.MirrorBoneName("UpperArm.L"));
        Assert.Equal("Thigh_L", ArmorHarnessAuthoring.MirrorBoneName("Thigh_R"));
        Assert.Equal("RightShoulder", ArmorHarnessAuthoring.MirrorBoneName("LeftShoulder"));
        Assert.Equal("chest", ArmorHarnessAuthoring.MirrorBoneName("chest"));

        var pos = new Vector3(0.22f, 1.35f, 0.14f);
        var rot = Quaternion.CreateFromYawPitchRoll(0.4f, -0.15f, 0.1f);
        ArmorHarnessAuthoring.MirrorPoseAcrossRigX(Vector3.Zero, Quaternion.Identity, pos, rot, out var mPos, out var mRot);

        Assert.Equal(-0.22f, mPos.X, 4);
        Assert.Equal(1.35f, mPos.Y, 4);
        Assert.Equal(0.14f, mPos.Z, 4);
        Assert.Equal(1f, mRot.Length(), 4);

        Vector3 origFwd = Vector3.Transform(Vector3.UnitZ, rot);
        Vector3 mirFwd = Vector3.Transform(Vector3.UnitZ, mRot);
        Assert.Equal(-origFwd.X, mirFwd.X, 3);
        Assert.Equal(origFwd.Y, mirFwd.Y, 3);
        Assert.Equal(origFwd.Z, mirFwd.Z, 3);

        var chest = ArmorHarnessAuthoring.CreateShapeTemplate("ChestPlate", "chest", Vector3.Zero, Quaternion.Identity);
        Assert.Equal(3, chest.Panels.Count);
        var harness = new ArmorHarnessPrototype { ID = "TestRig", Name = "TestRig", Parts = { chest } };
        string yaml = ArmorHarnessAuthoring.Serialize(harness);
        Assert.Contains("- type: armorHarness", yaml);
        Assert.Contains("id: TestRig", yaml);
        Assert.Contains("bone: \"chest\"", yaml);
    }

    [Fact]
    public void PlanetaryShell_QualificationAndCurvedPlanetaryArc()
    {
        // Small arms (.50 BMG = 45 g) stay local; 155 mm howitzer shell (43 kg @ 820 m/s past 250 m) promotes to tuple!
        Assert.False(PlanetaryShellSystem.QualifiesForPlanetaryFlight(0.045f, 900f, 300f));
        Assert.False(PlanetaryShellSystem.QualifiesForPlanetaryFlight(43f, 820f, 100f));
        Assert.True(PlanetaryShellSystem.QualifiesForPlanetaryFlight(43f, 820f, 260f));

        // Simulate a 155 mm artillery shell fired at 45 deg around a curved planet of radius 100 km (vacuum vs air).
        const double planetRadius = 100_000.0;
        (Vector3D<double> Position, Vector3D<double> Velocity) vac = (
            new Vector3D<double>(0.0, planetRadius + 10.0, 0.0),
            new Vector3D<double>(580.0, 580.0, 0.0));
        (Vector3D<double> Position, Vector3D<double> Velocity) air = vac;

        for (int step = 0; step < 800; step++) // 80 seconds at 0.1 s
        {
            var gVac = -vac.Position / vac.Position.Length * 9.81;
            var gAir = -air.Position / air.Position.Length * 9.81;
            PlanetaryShellSystem.StepTuple(ref vac, gVac, 43f, 155f, 0.29f, 0f, 0.1);
            PlanetaryShellSystem.StepTuple(ref air, gAir, 43f, 155f, 0.29f, 0.6f, 0.1);
        }

        // Vacuum shell travels tens of km laterally and curves back toward the planet; air drag shortens range noticeably.
        Assert.True(vac.Position.X > 40_000.0);
        Assert.True(air.Position.X < vac.Position.X * 0.90);
        Assert.True(vac.Velocity.Y < 0.0); // past apex, descending
    }

    [Fact]
    public void EnergyBallistics_FastBeamAttenuatesAtRange_SlowOrbKeepsFullPunch()
    {
        // Fast laser (falloff 35..90 m down to 0.22): full damage up close, steep drop at range.
        Assert.Equal(1f, FirearmEffectsSystem.ComputeEnergyAttenuation(20f, 35f, 90f, 0.22f), 4);
        float mid = FirearmEffectsSystem.ComputeEnergyAttenuation(62.5f, 35f, 90f, 0.22f);
        Assert.True(mid > 0.55f && mid < 0.85f);
        Assert.Equal(0.22f, FirearmEffectsSystem.ComputeEnergyAttenuation(120f, 35f, 90f, 0.22f), 4);

        // Slow plasma orb (start = 0): zero range falloff at any distance.
        Assert.Equal(1f, FirearmEffectsSystem.ComputeEnergyAttenuation(250f, 0f, 0f, 0.25f), 4);
    }

    [Fact]
    public void M1911Internals_AnimateSpringsSearDisconnectorAndMagFromMechanismState()
    {
        var mech = new WeaponMechanism
        {
            Bolt = "Slide",
            Trigger = "Trigger",
            Hammer = "Hammer",
            Magazine = "Magazine",
            Parts =
            {
                new MechanismPart { Name = "Slide", Bone = "slide", Travel = 0.047f },
                new MechanismPart { Name = "Trigger", Bone = "trigger", Travel = 0.004f },
                new MechanismPart { Name = "Hammer", Bone = "hammer", Travel = 0.021f },
                new MechanismPart { Name = "Barrel", Bone = "barrel", Travel = 0.004f },
                new MechanismPart { Name = "Magazine", Bone = "magazine", Travel = 0.13f }
            }
        };
        var state = new MechanismState { X = new[] { 0.047f, 0.004f, 0.021f, 0.004f, 0f } };
        var firearm = new FirearmComponent { Mechanism = state, MagazineRounds = 7 };
        var poses = new Dictionary<string, BonePose>();

        WeaponPose.Gun(mech, in firearm, poses);

        Assert.True(poses["recoil_spring"].Stretch < 0.55f);
        Assert.True(poses["mainspring"].Stretch < 0.80f);
        Assert.True(poses["mag_spring"].Stretch < 0.50f);
        Assert.True(poses["disconnector"].Move.Y < -0.003f);
        Assert.NotEqual(Quaternion.Identity, poses["sear"].Turn);
        Assert.NotEqual(Quaternion.Identity, poses["barrel_link"].Turn);
    }
}
