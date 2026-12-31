using System.Numerics;
using Asswipe.Shared.Animation;
using Xunit;

namespace Asswipe.ServerTests;

public sealed class ParametricAirTests
{
    [Fact]
    public void AirFlip_ConservationOfAngularMomentum_PeaksInTightTuckAndBrakesOnOpenOut()
    {
        float dt = 0.02f;
        float wSet = (ParametricAirModel.EvaluateFlipSpinAngleRad(0.08f + dt) - ParametricAirModel.EvaluateFlipSpinAngleRad(0.08f)) / dt;
        float wTuck = (ParametricAirModel.EvaluateFlipSpinAngleRad(0.50f + dt) - ParametricAirModel.EvaluateFlipSpinAngleRad(0.50f)) / dt;
        float wOpen = (ParametricAirModel.EvaluateFlipSpinAngleRad(0.90f + dt) - ParametricAirModel.EvaluateFlipSpinAngleRad(0.90f)) / dt;

        // Minimum moment of inertia during tight ball tuck must produce significantly higher angular velocity than Set or Open-Out!
        Assert.True(wTuck > wSet * 1.45f, $"Mid-tuck angular speed ({wTuck:F2}) should exceed Set ({wSet:F2})");
        Assert.True(wTuck > wOpen * 1.45f, $"Mid-tuck angular speed ({wTuck:F2}) should exceed Open-Out braking ({wOpen:F2})");
        Assert.InRange(ParametricAirModel.EvaluateFlipSpinAngleRad(1.0f), MathF.Tau - 1e-4f, MathF.Tau + 1e-4f);
    }

    [Fact]
    public void AirFlip_DirectionalHeadings_FrontBackAndSideFlipShapes()
    {
        var frontSet = ParametricAirModel.EvaluateAirFlip(new ParametricAirFlipInput { Phase = 0.08f, HeadingRad = 0f });
        var backSet = ParametricAirModel.EvaluateAirFlip(new ParametricAirFlipInput { Phase = 0.08f, HeadingRad = MathF.PI });
        var frontTuck = ParametricAirModel.EvaluateAirFlip(new ParametricAirFlipInput { Phase = 0.45f, HeadingRad = 0f });
        var frontOpen = ParametricAirModel.EvaluateAirFlip(new ParametricAirFlipInput { Phase = 0.88f, HeadingRad = 0f });
        var sideTuck = ParametricAirModel.EvaluateAirFlip(new ParametricAirFlipInput { Phase = 0.45f, HeadingRad = MathF.PI * 0.5f });

        // Back flip set throws arms significantly higher overhead & arches spine backward vs front flip forward whip!
        Assert.True(backSet.LeftArm.EndTarget.Y > frontSet.LeftArm.EndTarget.Y + 0.15f, "Back flip set throws arms high overhead");
        Assert.True(backSet.SpinePitchRad < 0f && frontSet.SpinePitchRad > 0f, "Back flip arches back on set; front flip flexes forward");

        // Tight tuck pulls feet far higher toward hips & tucks hands in on shins; open-out kicks feet down & flings arms wide!
        Assert.True(frontTuck.LeftLeg.EndTarget.Y > frontOpen.LeftLeg.EndTarget.Y + 0.35f, "Tight tuck draws feet high near hips");
        Assert.True(frontOpen.LeftArm.EndTarget.X > frontTuck.LeftArm.EndTarget.X + 0.20f, "Open-out flings arms wide to brake spin");
        Assert.True(MathF.Abs(sideTuck.SpineRollRad) > 0.10f, "Side flip curls laterally around roll axis");
    }

    [Fact]
    public void Freefall_HighAltitudeArchesDorsally_GroundProximityTransitionsToLandingBrace()
    {
        var arch = ParametricAirModel.EvaluateFreefall(new ParametricFreefallInput { FallSpeed = 16f, GroundDistance = 50f, Time = 0.5f });
        var brace = ParametricAirModel.EvaluateFreefall(new ParametricFreefallInput { FallSpeed = 16f, GroundDistance = 1.4f, Time = 0.5f });

        Assert.True(arch.Active && arch.BlendWeight > 0.95f);
        Assert.True(arch.SpinePitchRad < -0.15f && arch.ChestPitchRad < -0.15f, "Skydiving freefall arches spine dorsally for aerodynamic stability");
        Assert.True(brace.SpinePitchRad > 0.10f, "Ground-proximity brace folds forward to spot landing zone");
        Assert.True(brace.LeftLeg.EndTarget.Z > arch.LeftLeg.EndTarget.Z + 0.35f, "Ground-proximity brace brings feet forward under CoM");
    }

    [Fact]
    public void ZeroG_NasaNeutralBodyPosture_AndSpinCounterBalance()
    {
        var calm = ParametricAirModel.EvaluateZeroG(new ParametricZeroGInput { Time = 0f });
        var spinning = ParametricAirModel.EvaluateZeroG(new ParametricZeroGInput { Time = 0f, LocalSpin = new Vector3(0f, 3.0f, 0f) });

        Assert.True(calm.Active);
        // NASA-STD-3001: ~24 deg combined neck+head flexion, ~21 deg ankle plantarflexion, flexed knees forward of hips!
        Assert.InRange((calm.NeckPitchRad + calm.HeadPitchRad) * (180f / MathF.PI), 18f, 30f);
        Assert.InRange(calm.LeftLeg.EndPitchRad * (180f / MathF.PI), 16f, 26f);
        Assert.True(calm.LeftLeg.EndTarget.Z > 0.25f, "NASA NBP flexes hips forward ~52 deg placing feet ahead of pelvis");
        // Tumbling spin widens arms laterally to increase moment of inertia!
        Assert.True(spinning.LeftArm.EndTarget.X > calm.LeftArm.EndTarget.X + 0.15f, "Tumbling zero-G widens arms to counter-balance spin");
    }

    [Fact]
    public void FallRecovery_ZeroKeyframeShieldUkemiAndClutchRespect()
    {
        var shield = ParametricAirModel.EvaluateFallRecovery(new ParametricFallRecoveryInput { ProtectHeadWeight = 0.5f, FaceShieldWeight = 0.6f });
        var ukemiBack = ParametricAirModel.EvaluateFallRecovery(new ParametricFallRecoveryInput { BraceWeight = 1f, ImpactDirChar = -Vector3.UnitZ });
        var clutchedWrithe = ParametricAirModel.EvaluateFallRecovery(new ParametricFallRecoveryInput { WritheWeight = 1f, ArmClutchWeight = 1f, Time = 0.4f });

        Assert.True(shield.NeckPitchRad > 0.25f, "Head/face shield tucks chin tightly");
        Assert.True(shield.LeftArm.EndTarget.X < 0.15f, "Head/face shield crosses forearms over brow/face");
        Assert.True(ukemiBack.NeckPitchRad > 0.30f, "Backward Ukemi tucks chin hard to prevent skull whip");
        Assert.True(ukemiBack.LeftArm.EndTarget.X > 0.45f, "Backward Ukemi slaps arms out at ~40 deg to disperse shock");
        Assert.False(clutchedWrithe.DriveArms, "Pain writhe leaves arms to NerveSystem wound-clutch");
        Assert.True(clutchedWrithe.DriveLegs, "Pain writhe continues driving uneven leg kicks");
    }
}
