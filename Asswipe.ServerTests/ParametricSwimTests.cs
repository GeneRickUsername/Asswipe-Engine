using System.Numerics;
using Asswipe.Shared.Animation;
using Xunit;

namespace Asswipe.ServerTests;

public sealed class ParametricSwimTests
{
    private static readonly Vector3 LSh = new(+0.18f, 0.96f, +0.34f);
    private static readonly Vector3 RSh = new(-0.18f, 0.96f, +0.34f);
    private static readonly Vector3 LHip = new(+0.10f, 0.94f, -0.04f);
    private static readonly Vector3 RHip = new(-0.10f, 0.94f, -0.04f);

    [Fact]
    public void Breaststroke_StrictPhaseSeparation_OutsweepBreathAndWhipKick()
    {
        ParametricSwimSample Eval(float phase, float submerged = 0f) => ParametricSwimModel.Evaluate(
            new ParametricSwimInput { StrokePhase = phase, StrokingWeight = 1f, SubmergedWeight = submerged },
            LSh, RSh, LHip, RHip);

        var glide = Eval(0.05f);
        var outsweep = Eval(0.35f);
        var insweepBreath = Eval(0.52f);
        var heelDraw = Eval(0.68f);
        var whipKick = Eval(0.83f);
        var underwaterInsweep = Eval(0.52f, submerged: 1f);

        // 1. Glide: arms extended forward (+Z), narrow, legs straight back (-Z) and narrow
        Assert.True(glide.LeftArm.EndTarget.Z > LSh.Z + 0.45f, "Glide arms must reach straight forward");
        Assert.True(glide.LeftLeg.EndTarget.Z < LHip.Z - 0.75f, "Glide legs must extend straight back");
        Assert.True(MathF.Abs(glide.LeftLeg.EndTarget.X - LHip.X) < 0.08f, "Glide legs stay narrow");

        // 2. Outsweep (0.35): arms sweep VERY wide laterally while legs stay straight & streamlined!
        Assert.True(outsweep.LeftArm.EndTarget.X > LSh.X + 0.35f, "Outsweep must sweep left arm wide laterally");
        Assert.True(outsweep.RightArm.EndTarget.X < RSh.X - 0.35f, "Outsweep must sweep right arm wide laterally");
        Assert.True(outsweep.LeftLeg.EndTarget.Z < LHip.Z - 0.72f, "Legs must remain streamlined during arm outsweep");

        // 3. Insweep + Breath Lift (0.52): torso pitches UP dramatically on surface, arms tuck narrow under chest!
        Assert.True(insweepBreath.TrunkPitchRad < glide.TrunkPitchRad - 0.35f, "Surface breath lift must pitch torso up");
        Assert.True(insweepBreath.ChestPitchRad < -0.15f, "Thoracic chest must extend upward to breathe");
        Assert.True(insweepBreath.LeftArm.EndTarget.X < outsweep.LeftArm.EndTarget.X - 0.35f, "Insweep pulls hands inward under chest");
        // Underwater suppresses surface breath lift!
        Assert.True(underwaterInsweep.TrunkPitchRad > insweepBreath.TrunkPitchRad + 0.35f, "Underwater breaststroke suppresses breath lift");

        // 4. Heel Draw (0.68): heels pull forward toward glutes, ankles dorsiflexed to catch water
        Assert.True(heelDraw.LeftLeg.EndTarget.Z > glide.LeftLeg.EndTarget.Z + 0.30f, "Heels must draw up toward glutes");
        Assert.True(heelDraw.LeftLeg.EndPitchRad < 0f, "Ankles dorsiflex during whip-kick catch");

        // 5. Whip Kick (0.83): feet sweep wide outward in V-whip while arms are locked forward in streamline!
        Assert.True(whipKick.LeftLeg.EndTarget.X > LHip.X + 0.28f, "Whip kick thrusts feet wide laterally");
        Assert.True(whipKick.LeftArm.EndTarget.Z > LSh.Z + 0.45f, "Arms lock straight forward during whip kick");
    }

    [Fact]
    public void Sidestroke_SideRoll_LeadOarPull_ChestMeetAndAsymmetricScissorKick()
    {
        ParametricSwimSample Eval(float phase, float aside = 1f) => ParametricSwimModel.Evaluate(
            new ParametricSwimInput { StrokePhase = phase, StrokingWeight = 1f, AsideWeight = aside },
            LSh, RSh, LHip, RHip);

        var glide = Eval(0.05f);
        var oarPull = Eval(0.36f);
        var chestMeet = Eval(0.54f);
        var glideLeft = Eval(0.05f, aside: -1f);

        // 1. Body rolls ~78 deg onto right side (+1) or left side (-1)
        Assert.InRange(glide.SpineRollRad, 1.20f, 1.50f);
        Assert.InRange(glideLeft.SpineRollRad, -1.50f, -1.20f);

        // 2. Glide (Aside = +1 -> Right arm = bottom/lead forward, Left arm = top/trail along hip!)
        Assert.True(glide.RightArm.EndTarget.Z > RSh.Z + 0.45f, "Bottom lead arm extends straight forward in side-glide");
        Assert.True(glide.LeftArm.EndTarget.Z < LSh.Z - 0.35f, "Top trail arm rests back along hip in side-glide");

        // 3. Lead Oar Pull (0.36): bottom lead arm sweeps deeply downward (-Y)
        Assert.True(oarPull.RightArm.EndTarget.Y < RSh.Y - 0.35f, "Lead arm pulls deeply downward like an oar");

        // 4. Chest Meet + Asymmetric Scissor Kick (0.54): top leg swings toward chest (+X), bottom leg extends behind (-X)!
        Assert.True(chestMeet.LeftArm.EndTarget.Z > glide.LeftArm.EndTarget.Z + 0.45f, "Top trail arm slides forward to chest");
        Assert.True(chestMeet.LeftLeg.EndTarget.X > LHip.X + 0.30f, "Top leg swings forward toward chest (+X) in scissor cock");
        Assert.True(chestMeet.RightLeg.EndTarget.X < RHip.X - 0.30f, "Bottom leg swings backward (-X) in scissor cock");
    }

    [Fact]
    public void TreadingWater_Eggbeater180OutOfPhaseAndHorizontalSculling()
    {
        var uprightLSh = new Vector3(+0.18f, 1.44f, 0f);
        var uprightRSh = new Vector3(-0.18f, 1.44f, 0f);
        var uprightLHip = new Vector3(+0.10f, 0.94f, 0f);
        var uprightRHip = new Vector3(-0.10f, 0.94f, 0f);

        var p0 = ParametricSwimModel.Evaluate(new ParametricSwimInput { TreadPhase = 0.00f, StrokingWeight = 0f }, uprightLSh, uprightRSh, uprightLHip, uprightRHip);
        var p25 = ParametricSwimModel.Evaluate(new ParametricSwimInput { TreadPhase = 0.25f, StrokingWeight = 0f }, uprightLSh, uprightRSh, uprightLHip, uprightRHip);
        var p50 = ParametricSwimModel.Evaluate(new ParametricSwimInput { TreadPhase = 0.50f, StrokingWeight = 0f }, uprightLSh, uprightRSh, uprightLHip, uprightRHip);
        var p75 = ParametricSwimModel.Evaluate(new ParametricSwimInput { TreadPhase = 0.75f, StrokingWeight = 0f }, uprightLSh, uprightRSh, uprightLHip, uprightRHip);

        // Upright athletic posture
        Assert.InRange(p0.TrunkPitchRad, 0.15f, 0.35f);
        Assert.True(p0.HandCupCurl is > 0.15f and < 0.45f, "Hands stay gently cupped for hydrodynamic sculling");

        // Left & right feet are 180 deg out of phase: at p=0 left is wide out-kick while right is tucked inward; reversed at p=0.5!
        float lOut0 = p0.LeftLeg.EndTarget.X - uprightLHip.X;
        float rOut0 = uprightRHip.X - p0.RightLeg.EndTarget.X;
        float lOut50 = p50.LeftLeg.EndTarget.X - uprightLHip.X;
        float rOut50 = uprightRHip.X - p50.RightLeg.EndTarget.X;
        Assert.True(lOut0 > rOut0 + 0.18f, "At phase 0 left leg is in wide out-kick while right leg recovers inward");
        Assert.True(rOut50 > lOut50 + 0.18f, "At phase 0.5 right leg is in wide out-kick while left leg recovers inward");

        // Hands oscillate laterally across a full ~28 cm horizontal scull per hand (p=0.25 wide vs p=0.75 inner)
        Assert.True(p25.LeftArm.EndTarget.X - p75.LeftArm.EndTarget.X > 0.22f, "Hands sweep laterally during sculling");
    }

    [Fact]
    public void AllSwimModesAndBlends_RemainFiniteAcrossFullCycle()
    {
        for (int i = 0; i <= 20; i++)
        {
            float p = i / 20f;
            foreach (var input in new[]
            {
                new ParametricSwimInput { TreadPhase = p, StrokingWeight = 0f },
                new ParametricSwimInput { StrokePhase = p, StrokingWeight = 1f },
                new ParametricSwimInput { StrokePhase = p, StrokingWeight = 1f, AsideWeight = 1f },
                new ParametricSwimInput { StrokePhase = p, StrokingWeight = 1f, AsideWeight = -1f },
                new ParametricSwimInput { StrokePhase = p, StrokingWeight = 1f, SubmergedWeight = 1f, PitchDownRad = 0.5f },
                new ParametricSwimInput { FlailPhase = p, FlailWeight = 1f },
                new ParametricSwimInput { TreadPhase = p, StrokePhase = p, FlailPhase = p, StrokingWeight = 0.5f, AsideWeight = 0.5f, FlailWeight = 0.3f },
            })
            {
                var s = ParametricSwimModel.Evaluate(in input, LSh, RSh, LHip, RHip);
                Assert.True(float.IsFinite(s.PelvisHeight) && float.IsFinite(s.TrunkPitchRad) && float.IsFinite(s.SpineRollRad));
                Assert.True(float.IsFinite(s.LeftArm.EndTarget.X) && float.IsFinite(s.RightArm.EndTarget.Z));
                Assert.True(float.IsFinite(s.LeftLeg.EndTarget.X) && float.IsFinite(s.RightLeg.EndTarget.Z));
                Assert.InRange(s.LeftArm.PoleDir.Length(), 0.99f, 1.01f);
                Assert.InRange(s.RightLeg.PoleDir.Length(), 0.99f, 1.01f);
            }
        }
    }
}
