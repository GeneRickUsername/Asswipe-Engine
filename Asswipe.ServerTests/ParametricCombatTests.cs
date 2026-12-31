using System.Numerics;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Prototypes.Combat;
using Xunit;

namespace Asswipe.ServerTests;

public class ParametricCombatTests
{
    private static ParametricCombatInput BaseInput(
        SwordSchool sword = SwordSchool.WesternLongsword,
        UnarmedSchool unarmed = UnarmedSchool.BoxingMuayThai,
        WeaponGripStyle grip = WeaponGripStyle.TwoHanded,
        WeaponDrawStyle draw = WeaponDrawStyle.WesternCrossDraw,
        CombatGuardKind guard = CombatGuardKind.Pflug,
        CombatTechniqueKind tech = CombatTechniqueKind.None,
        float phase = 0.5f,
        bool armed = true) => new()
    {
        SwordStyle = sword,
        UnarmedStyle = unarmed,
        GripStyle = grip,
        DrawStyle = draw,
        Guard = guard,
        Technique = tech,
        Phase = phase,
        Armed = armed,
        SupportSocketOffsetZ = grip == WeaponGripStyle.HalfSword ? 0.24f : -0.107f,
        HipY = 0.96f,
        HipX = 0.10f,
        FootY = 0.11f,
        ShoulderHalfWidth = 0.185f,
        ArmLength = 0.58f,
        LegLength = 0.86f,
    };

    private static void AssertFinite(Vector3 v)
    {
        Assert.True(float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z), $"Non-finite vector {v}");
    }

    [Fact]
    public void AllGuardsAndTechniques_ProduceFiniteNormalizedBiomechanicalSamples()
    {
        foreach (CombatGuardKind guard in Enum.GetValues<CombatGuardKind>())
        {
            bool armed = guard is not (CombatGuardKind.BoxingHighGuard or CombatGuardKind.MuayThaiLongGuard or CombatGuardKind.WrestlingStance);
            var s = ParametricCombatModel.Evaluate(BaseInput(guard: guard, tech: CombatTechniqueKind.None, armed: armed));
            Assert.True(s.Active);
            AssertFinite(s.PelvisOffset);
            AssertFinite(s.LeftArm.EndTarget);
            AssertFinite(s.RightArm.EndTarget);
            AssertFinite(s.LeftLeg.EndTarget);
            AssertFinite(s.RightLeg.EndTarget);
            if (s.HasBladeOrientation)
            {
                Assert.InRange(s.BladeDir.Length(), 0.95f, 1.05f);
                Assert.InRange(s.EdgeNormal.Length(), 0.95f, 1.05f);
            }
        }

        foreach (CombatTechniqueKind tech in Enum.GetValues<CombatTechniqueKind>())
        {
            if (tech == CombatTechniqueKind.None) continue;
            var spec = CombatStyleCatalog.SpecOf(tech);
            for (int i = 0; i <= 4; i++)
            {
                var s = ParametricCombatModel.Evaluate(BaseInput(tech: tech, phase: i * 0.25f, armed: spec.UsesBlade));
                Assert.True(s.Active);
                AssertFinite(s.PelvisOffset);
                AssertFinite(s.LeftArm.EndTarget);
                AssertFinite(s.RightArm.EndTarget);
                AssertFinite(s.LeftLeg.EndTarget);
                AssertFinite(s.RightLeg.EndTarget);
            }
        }
    }

    [Fact]
    public void WesternVsEasternStances_DifferInPelvicBladingAndFootLead()
    {
        var pflug = ParametricCombatModel.Evaluate(BaseInput(sword: SwordSchool.WesternLongsword, guard: CombatGuardKind.Pflug, armed: true));
        var chudan = ParametricCombatModel.Evaluate(BaseInput(sword: SwordSchool.EasternKenjutsu, guard: CombatGuardKind.Chudan, armed: true));

        // Western Longsword Pflug has strongly bladed hips (>25 deg) with left foot forward;
        // Eastern Kendo Chudan has squared hips (<15 deg) with right foot forward!
        Assert.True(MathF.Abs(pflug.PelvisYawRad) > MathF.Abs(chudan.PelvisYawRad) + 0.25f);
        Assert.True(pflug.LeftLeg.EndTarget.Z > pflug.RightLeg.EndTarget.Z + 0.15f);
        Assert.True(chudan.RightLeg.EndTarget.Z > chudan.LeftLeg.EndTarget.Z + 0.10f);
    }

    [Fact]
    public void GripStyles_DistinctlyPositionSupportHandAndBladeDirection()
    {
        var twoHand = ParametricCombatModel.Evaluate(BaseInput(grip: WeaponGripStyle.TwoHanded, guard: CombatGuardKind.Pflug));
        var halfSword = ParametricCombatModel.Evaluate(BaseInput(grip: WeaponGripStyle.HalfSword, guard: CombatGuardKind.HalfSwordGuard));
        var oneHand = ParametricCombatModel.Evaluate(BaseInput(grip: WeaponGripStyle.OneHanded, guard: CombatGuardKind.Pflug));
        var reverse = ParametricCombatModel.Evaluate(BaseInput(grip: WeaponGripStyle.ReverseGrip, guard: CombatGuardKind.Pflug));

        Assert.True(twoHand.LockSupportToWeapon);
        Assert.True(twoHand.SupportOffsetAlongBlade < -0.05f); // Pommel grip behind primary hand
        Assert.True(halfSword.LockSupportToWeapon);
        Assert.True(halfSword.SupportOffsetAlongBlade > 0.15f); // Mid-blade half-sword choke grip ahead of primary hand
        Assert.False(oneHand.LockSupportToWeapon); // Free off-hand
        Assert.True(Vector3.Dot(twoHand.BladeDir, reverse.BladeDir) < 0f); // Reverse grip inverts blade vector
    }

    [Fact]
    public void IaidoNukitsuke_ExecutesSayaBikiCounterPullAndExplosiveDrawCut()
    {
        var chamber = ParametricCombatModel.Evaluate(BaseInput(
            sword: SwordSchool.EasternKenjutsu, grip: WeaponGripStyle.OneHanded, draw: WeaponDrawStyle.IaidoNukitsuke,
            tech: CombatTechniqueKind.Nukitsuke, phase: 0.20f, armed: true));
        var sayabanare = ParametricCombatModel.Evaluate(BaseInput(
            sword: SwordSchool.EasternKenjutsu, grip: WeaponGripStyle.OneHanded, draw: WeaponDrawStyle.IaidoNukitsuke,
            tech: CombatTechniqueKind.Nukitsuke, phase: 0.56f, armed: true));
        var strike = ParametricCombatModel.Evaluate(BaseInput(
            sword: SwordSchool.EasternKenjutsu, grip: WeaponGripStyle.OneHanded, draw: WeaponDrawStyle.IaidoNukitsuke,
            tech: CombatTechniqueKind.Nukitsuke, phase: 0.78f, armed: true));

        // Left hand performs saya-biki (pulls scabbard rearward >= 0.14m from chamber to sayabanare, staying rearward in strike!)
        Assert.True(sayabanare.LeftArm.EndTarget.Z < chamber.LeftArm.EndTarget.Z - 0.14f);
        Assert.True(strike.LeftArm.EndTarget.Z < chamber.LeftArm.EndTarget.Z - 0.02f);
        // Right hand acquires tsuka cleanly IN FRONT of belly (+Z > 0.14 m) then sweeps explosively out to right front (-X, +Z)
        Assert.True(chamber.RightArm.EndTarget.X > 0f && chamber.RightArm.EndTarget.Z > 0.14f,
            $"Expected front-left tsuka grip, got ({chamber.RightArm.EndTarget.X:0.000}, {chamber.RightArm.EndTarget.Z:0.000})");
        Assert.True(strike.RightArm.EndTarget.X < -0.15f);
        Assert.True(strike.RightArm.EndTarget.Z > chamber.RightArm.EndTarget.Z + 0.15f);

        // Western Left-Hip Cross-Draw keeps sword collinear along bore until full tip clearance (0.875 m) while off-hand braces left scabbard!
        var westMid = ParametricCombatModel.Evaluate(BaseInput(
            sword: SwordSchool.WesternLongsword, grip: WeaponGripStyle.TwoHanded, draw: WeaponDrawStyle.WesternCrossDraw,
            tech: CombatTechniqueKind.DrawWeapon, phase: 0.45f, armed: true));
        Assert.True(westMid.PinBladeToLiveBore && westMid.PinOffHandToLiveMouth && westMid.AlignWeaponOriginToTarget);
        Assert.True(westMid.LeftArm.EndTarget.X > 0.10f, "Off-hand must grip left-hip scabbard during Western cross-draw");
        Assert.InRange(westMid.LiveBoreDistance, 0.30f, 0.75f);

        // Eastern Iaido Noto mune-slide aims blade straight through live koiguchi mouth before collinear bore insertion!
        var notoMune = ParametricCombatModel.Evaluate(BaseInput(
            sword: SwordSchool.EasternKenjutsu, grip: WeaponGripStyle.OneHanded, draw: WeaponDrawStyle.IaidoNukitsuke,
            tech: CombatTechniqueKind.StowWeapon, phase: 0.42f, armed: true));
        var notoSeat = ParametricCombatModel.Evaluate(BaseInput(
            sword: SwordSchool.EasternKenjutsu, grip: WeaponGripStyle.OneHanded, draw: WeaponDrawStyle.IaidoNukitsuke,
            tech: CombatTechniqueKind.StowWeapon, phase: 0.85f, armed: true));
        Assert.True(notoMune.PinMuneToLiveMouth && notoMune.PinOffHandToLiveMouth);
        Assert.True(notoSeat.PinBladeToLiveBore && notoSeat.LiveBoreDistance < 0.35f);
    }

    [Fact]
    public void UnarmedKineticChain_BoxingCrossAndMuayThaiRoundhouse()
    {
        var cross = ParametricCombatModel.Evaluate(BaseInput(
            unarmed: UnarmedSchool.BoxingMuayThai, guard: CombatGuardKind.BoxingHighGuard,
            tech: CombatTechniqueKind.Cross, phase: 0.56f, armed: false));
        // Rear right hand extends far forward while lead left hand stays glued high near jaw; rear foot peels onto ball
        Assert.True(cross.RightArm.EndTarget.Z > cross.LeftArm.EndTarget.Z + 0.35f);
        Assert.True(cross.LeftArm.EndTarget.Y > 1.30f);
        Assert.True(cross.RightLeg.AnklePitchRad > 0.30f);

        var kick = ParametricCombatModel.Evaluate(BaseInput(
            unarmed: UnarmedSchool.BoxingMuayThai, guard: CombatGuardKind.MuayThaiLongGuard,
            tech: CombatTechniqueKind.RoundhouseKick, phase: 0.55f, armed: false));
        // Right kicking leg rises above hip height while left standing foot stays grounded and kicking-side right arm whips down/back
        Assert.False(kick.RightFootGrounded);
        Assert.True(kick.LeftFootGrounded);
        Assert.True(kick.RightLeg.EndTarget.Y > 1.05f);
        Assert.True(kick.RightArm.EndTarget.Z < kick.LeftArm.EndTarget.Z);
    }

    [Fact]
    public void JudoOGoshiHipThrow_DropsHipsDeepAndTurnsBackToOpponent()
    {
        var tsukuri = ParametricCombatModel.Evaluate(BaseInput(
            unarmed: UnarmedSchool.JudoRingen, guard: CombatGuardKind.WrestlingStance,
            tech: CombatTechniqueKind.HipThrowOGoshi, phase: 0.52f, armed: false));
        var finish = ParametricCombatModel.Evaluate(BaseInput(
            unarmed: UnarmedSchool.JudoRingen, guard: CombatGuardKind.WrestlingStance,
            tech: CombatTechniqueKind.HipThrowOGoshi, phase: 0.85f, armed: false));

        // Deep hip drop during Tsukuri (entry) with ~145+ deg hip rotation, followed by upward Kake drive
        Assert.True(tsukuri.PelvisOffset.Y < -0.22f);
        Assert.True(MathF.Abs(tsukuri.PelvisYawRad) > 2.2f);
        Assert.True(finish.PelvisOffset.Y > tsukuri.PelvisOffset.Y + 0.12f);
    }

    [Fact]
    public void MixAndMatchCatalog_ResolvesWesternSwordWithJudoClinchAndUnarmedMuayThai()
    {
        var westSword = CombatStyleCatalog.ResolveTechnique(
            SwordSchool.WesternLongsword, UnarmedSchool.JudoRingen, WeaponGripStyle.TwoHanded,
            armed: true, default, heavy: true, inClinch: false, comboIndex: 0);
        var judoClinch = CombatStyleCatalog.ResolveTechnique(
            SwordSchool.WesternLongsword, UnarmedSchool.JudoRingen, WeaponGripStyle.TwoHanded,
            armed: false, MoveDirection.Left, heavy: false, inClinch: true, comboIndex: 0);
        var eastSword = CombatStyleCatalog.ResolveTechnique(
            SwordSchool.EasternKenjutsu, UnarmedSchool.BoxingMuayThai, WeaponGripStyle.TwoHanded,
            armed: true, default, heavy: true, inClinch: false, comboIndex: 0);
        var halfSwordStich = CombatStyleCatalog.ResolveTechnique(
            SwordSchool.WesternLongsword, UnarmedSchool.BoxingMuayThai, WeaponGripStyle.HalfSword,
            armed: true, default, heavy: false, inClinch: false, comboIndex: 0);

        Assert.Equal(CombatTechniqueKind.Zornhau, westSword.Kind);
        Assert.Equal(CombatTechniqueKind.HipThrowOGoshi, judoClinch.Kind);
        Assert.Equal(CombatTechniqueKind.ShomenUchi, eastSword.Kind);
        Assert.Equal(CombatTechniqueKind.Stich, halfSwordStich.Kind);
    }

    [Fact]
    public void NamelessBaseStance_HasZeroFamiliarityCost_WhileUntrainedSpecializedStylesIncurPenalties()
    {
        var comp = new Asswipe.Shared.Components.Combat.CombatStyleComponent(); // Defaults to Nameless!
        Assert.Equal(SwordSchool.Nameless, comp.SwordStyle);
        Assert.Equal(UnarmedSchool.Nameless, comp.UnarmedStyle);

        var namelessArmed = comp.CurrentCost(armed: true);
        var namelessUnarmed = comp.CurrentCost(armed: false);
        Assert.Equal(StyleFamiliarityCost.Mastered, namelessArmed);
        Assert.Equal(StyleFamiliarityCost.Mastered, namelessUnarmed);

        // Switching to untrained WesternLongsword incurs slower windup/recovery, reduced damage, extra stamina, roll penalties & form sloppiness!
        comp.SwordStyle = SwordSchool.WesternLongsword;
        var untrained = comp.CurrentCost(armed: true);
        Assert.True(untrained.WindupMult > 1.25f);
        Assert.True(untrained.RecoveryMult > 1.30f);
        Assert.True(untrained.DamageMult < 0.80f);
        Assert.True(untrained.StaminaMult > 1.40f);
        Assert.True(untrained.AttackRollPenalty <= -2);
        Assert.True(untrained.FormSloppiness > 0.80f);

        // Practice improves familiarity organically until mastery reaches zero penalty!
        for (int i = 0; i < 80; i++) comp.RecordPractice(armed: true, 0.02f);
        var mastered = comp.CurrentCost(armed: true);
        Assert.Equal(StyleFamiliarityCost.Mastered, mastered);
    }

    [Fact]
    public void OGoshiAndSeoiNage_RotateStanceFeetWithPelvisSoLegsNeverCrossOrClip()
    {
        foreach (var tech in new[] { CombatTechniqueKind.HipThrowOGoshi, CombatTechniqueKind.ShoulderThrowSeoiNage })
        {
            foreach (float p in new[] { 0.45f, 0.55f, 0.78f })
            {
                var s = ParametricCombatModel.Evaluate(BaseInput(
                    unarmed: UnarmedSchool.JudoRingen, guard: CombatGuardKind.WrestlingStance,
                    tech: tech, phase: p, armed: false));
                // Horizontal separation between left & right feet must remain wide (>= 0.35m) with ZERO crossing!
                Vector2 fL = new(s.LeftLeg.EndTarget.X, s.LeftLeg.EndTarget.Z);
                Vector2 fR = new(s.RightLeg.EndTarget.X, s.RightLeg.EndTarget.Z);
                Assert.True((fL - fR).Length() >= 0.35f, $"{tech} p={p}: feet too close {(fL - fR).Length():0.00}m");

                // Left foot must stay on the rotated +X hip side (same hemisphere as rotated left hip offset!)
                float c = MathF.Cos(s.PelvisYawRad), sn = MathF.Sin(s.PelvisYawRad);
                Vector2 rotatedLeftAxis = new(c, -sn);
                float sepAlongHipAxis = Vector2.Dot(fL - fR, rotatedLeftAxis);
                Assert.True(sepAlongHipAxis > 0.30f, $"{tech} p={p}: legs crossed! dot={sepAlongHipAxis:0.00}");
            }
        }
    }

    [Fact]
    public void MuayThaiRoundhouse_ExtendsKickingLegCleanlyAndBalancesOverStandingFoot()
    {
        var kick = ParametricCombatModel.Evaluate(BaseInput(
            unarmed: UnarmedSchool.BoxingMuayThai, guard: CombatGuardKind.MuayThaiLongGuard,
            tech: CombatTechniqueKind.RoundhouseKick, phase: 0.52f, armed: false));

        // Pelvis shifts cleanly toward standing left foot (+X) for balance, and kicking right leg extends >= 0.72m from pelvis!
        Assert.True(kick.PelvisOffset.X > 0.08f);
        Vector3 pelvisPos = new(kick.PelvisOffset.X, 0.96f + kick.PelvisOffset.Y, kick.PelvisOffset.Z);
        float reach = (kick.RightLeg.EndTarget - pelvisPos).Length();
        Assert.True(reach > 0.72f, $"Roundhouse kick folded too tight: reach={reach:0.00}m");
        Assert.True(kick.RightLeg.EndTarget.Y > 1.20f);
        // Front of kicking knee / shin / plantarflexed toe must point INWARD toward midline (+X), never outward (-X)!
        Assert.True(kick.RightLeg.PoleDir.X > 0.5f, $"Roundhouse knee/toe pointed wrong way: PoleDir={kick.RightLeg.PoleDir}");
    }
}
