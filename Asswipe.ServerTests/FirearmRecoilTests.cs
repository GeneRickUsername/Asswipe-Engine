using System.Numerics;
using Asswipe.Shared.Weapons;
using Xunit;

namespace Asswipe.ServerTests;

public sealed class FirearmRecoilTests
{
    [Fact]
    public void ShotImpulse_SendsFirearmMoreUpThanBack()
    {
        var rifle = new FirearmRecoilModel.WeaponMassInfo(3.6f, 0.07f, 0.094f);
        var pistol = new FirearmRecoilModel.WeaponMassInfo(1.2f, 0.012f, 0.076f);

        var rifleShot = FirearmRecoilModel.ComputeShotImpulse(
            new Vector3(0f, 0.1f, -1.1f), 3f, 0.022f, 0.012f, in rifle, twoHanded: true, sideRand: 0.5f, climbRand: 1f);
        var pistolShot = FirearmRecoilModel.ComputeShotImpulse(
            new Vector3(0f, 0.3f, -1.9f), 10f, 0.06f, 0.02f, in pistol, twoHanded: true, sideRand: 0.5f, climbRand: 1f);

        Assert.True(rifleShot.LinearVelocity.Y > MathF.Abs(rifleShot.LinearVelocity.Z) * 1.5f,
            $"Expected rifle upward hop ({rifleShot.LinearVelocity.Y:F2}) > 1.5x rearward shove ({MathF.Abs(rifleShot.LinearVelocity.Z):F2}).");
        Assert.True(pistolShot.LinearVelocity.Y > MathF.Abs(pistolShot.LinearVelocity.Z) * 1.5f,
            $"Expected pistol upward hop ({pistolShot.LinearVelocity.Y:F2}) > 1.5x rearward shove ({MathF.Abs(pistolShot.LinearVelocity.Z):F2}).");
        Assert.True(rifleShot.PitchVelocity > 1.0f);
        Assert.True(pistolShot.PitchVelocity > 4.0f);
    }

    [Fact]
    public void OneHanding_SeverelyAmplifiesRecoilAndSlowsRecovery()
    {
        var rifle = new FirearmRecoilModel.WeaponMassInfo(3.6f, 0.07f, 0.094f);
        var twoHandShot = FirearmRecoilModel.ComputeShotImpulse(
            new Vector3(0f, 0.1f, -1.1f), 3f, 0.022f, 0.012f, in rifle, twoHanded: true, sideRand: 0.8f, climbRand: 1f);
        var oneHandShot = FirearmRecoilModel.ComputeShotImpulse(
            new Vector3(0f, 0.1f, -1.1f), 3f, 0.022f, 0.012f, in rifle, twoHanded: false, sideRand: 0.8f, climbRand: 1f);

        Assert.True(oneHandShot.PitchVelocity >= twoHandShot.PitchVelocity * 2.5f,
            $"Expected severe one-handed muzzle climb ({oneHandShot.PitchVelocity:F2}) >= 2.5x two-handed ({twoHandShot.PitchVelocity:F2}).");
        Assert.True(MathF.Abs(oneHandShot.YawVelocity) >= MathF.Abs(twoHandShot.YawVelocity) * 3.0f,
            $"Expected severe one-handed yaw whip ({oneHandShot.YawVelocity:F2}) >= 3x two-handed ({twoHandShot.YawVelocity:F2}).");
        Assert.True(MathF.Abs(oneHandShot.RollVelocity) >= MathF.Abs(twoHandShot.RollVelocity) * 3.0f);
        Assert.True(oneHandShot.LinearVelocity.Y > twoHandShot.LinearVelocity.Y * 1.4f);

        var twoHandling = FirearmRecoilModel.ComputeHandling(rifle.MassKg, rifle.Inertia, twoHanded: true);
        var oneHandling = FirearmRecoilModel.ComputeHandling(rifle.MassKg, rifle.Inertia, twoHanded: false);
        Assert.True(oneHandling.RotStiffness < twoHandling.RotStiffness * 0.5f);
        Assert.True(oneHandling.FollowFrequency < twoHandling.FollowFrequency * 0.7f);
    }

    [Fact]
    public void HeavierWeapons_MoveSlower_ButResistRecoilMore()
    {
        var light = new FirearmRecoilModel.WeaponMassInfo(1.2f, 0.012f, 0.075f);
        var medium = new FirearmRecoilModel.WeaponMassInfo(3.6f, 0.07f, 0.075f);
        var heavy = new FirearmRecoilModel.WeaponMassInfo(6.0f, 0.12f, 0.075f);

        var lightH = FirearmRecoilModel.ComputeHandling(light.MassKg, light.Inertia, twoHanded: true);
        var medH = FirearmRecoilModel.ComputeHandling(medium.MassKg, medium.Inertia, twoHanded: true);
        var heavyH = FirearmRecoilModel.ComputeHandling(heavy.MassKg, heavy.Inertia, twoHanded: true);

        // Heavier weapons are slower to move, turn, and ADS.
        Assert.True(heavyH.FollowFrequency < medH.FollowFrequency && medH.FollowFrequency < lightH.FollowFrequency);
        Assert.True(heavyH.TurnSpeed < medH.TurnSpeed && medH.TurnSpeed < lightH.TurnSpeed);
        Assert.True(heavyH.AdsSpeed < medH.AdsSpeed && medH.AdsSpeed < lightH.AdsSpeed);

        // For the exact same cartridge impulse, heavier weapons recoil less.
        var kick = new Vector3(0f, 0.2f, -1.6f);
        var lightS = FirearmRecoilModel.ComputeShotImpulse(kick, 6f, 0.04f, 0.015f, in light, twoHanded: true, sideRand: 0.5f);
        var medS = FirearmRecoilModel.ComputeShotImpulse(kick, 6f, 0.04f, 0.015f, in medium, twoHanded: true, sideRand: 0.5f);
        var heavyS = FirearmRecoilModel.ComputeShotImpulse(kick, 6f, 0.04f, 0.015f, in heavy, twoHanded: true, sideRand: 0.5f);

        Assert.True(heavyS.LinearVelocity.Y < medS.LinearVelocity.Y && medS.LinearVelocity.Y < lightS.LinearVelocity.Y);
        Assert.True(heavyS.PitchVelocity < medS.PitchVelocity && medS.PitchVelocity < lightS.PitchVelocity);
    }
}
