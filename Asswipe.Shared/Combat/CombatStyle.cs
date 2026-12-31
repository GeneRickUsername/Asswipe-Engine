using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>
/// Swordsmanship tradition governing stance geometry, blade guards, and cutting mechanics.
/// Every specialized school is an explicit biomechanical derivation of <see cref="Nameless"/>.
/// </summary>
public enum SwordSchool : byte
{
    /// <summary>Universal default weapon foundation: intuitive mid-guard, balanced footing, zero familiarity penalty.</summary>
    Nameless,
    /// <summary>Historical European Longsword (Liechtenauer / Fiore): derives from Nameless with deep blading, passing footwork, lever grip &amp; Meisterhau.</summary>
    WesternLongsword,
    /// <summary>Japanese Kenjutsu / Kendo / Iaido: derives from Nameless with upright suri-ashi, tenouchi grip, Kamae &amp; Saya-biki Iaido.</summary>
    EasternKenjutsu,
}

/// <summary>
/// Unarmed striking &amp; grappling tradition (freely mixable with any <see cref="SwordSchool"/>).
/// Every specialized unarmed art derives from <see cref="Nameless"/>.
/// </summary>
public enum UnarmedSchool : byte
{
    /// <summary>Universal instinctive brawling &amp; shoving: zero familiarity penalty, natural balance.</summary>
    Nameless,
    /// <summary>Boxing &amp; Muay Thai: derives from Nameless with tight chin-tucked guard, hip rotation, elbows, knees &amp; shin kicks.</summary>
    BoxingMuayThai,
    /// <summary>Judo &amp; German Ringen: derives from Nameless with deep wrestling hips, underhooks, hip/shoulder throws &amp; leg reaps.</summary>
    JudoRingen,
}

/// <summary>Live weapon grip configuration (modifiable mid-fight for leverage, reach, mordhau, or off-hand clinch access).</summary>
public enum WeaponGripStyle : byte
{
    /// <summary>Standard two-handed lever grip (primary hand near guard, support hand on pommel / tsukagashira).</summary>
    TwoHanded,
    /// <summary>Single-handed grip leaving off-hand free for counterbalance, parry-check, or clinch grappling.</summary>
    OneHanded,
    /// <summary>Half-swording (Halbschwert): support hand grips mid-blade (Choke grip) for armored point control &amp; close-quarters leverage.</summary>
    HalfSword,
    /// <summary>Reverse / icepick grip (blade inverted along forearm for tight infighting and downward thrusts).</summary>
    ReverseGrip,
}

/// <summary>Scabbard draw and stow methodology.</summary>
public enum WeaponDrawStyle : byte
{
    /// <summary>Western hip cross-draw / stow: off-hand steadies scabbard mouth while primary arm extracts cleanly along bore into guard.</summary>
    WesternCrossDraw,
    /// <summary>Eastern Iaido Nukitsuke &amp; Noto: off-hand saya-biki pullback + explosive draw-cut; reverse thumb-guided koiguchi sheathing.</summary>
    IaidoNukitsuke,
}

/// <summary>Explicit combat guard postures across the Nameless base stance, Western Longsword, Eastern Kenjutsu, and Unarmed arts.</summary>
public enum CombatGuardKind : byte
{
    // Universal "Nameless" Foundation (default stance every moveset derives from!)
    NamelessArmed,
    NamelessUnarmed,
    // Western HEMA Longsword (Liechtenauer Vier Leger + Nebenhut / Kron / Schrankhut / Half-Sword)
    VomTag,
    Ochs,
    Pflug,
    Alber,
    HalfSwordGuard,
    Kron,
    Nebenhut,
    Schrankhut,
    // Eastern Kenjutsu / Kendo (Go-ho-no-kamae + Kasumi)
    Chudan,
    Jodan,
    Hasso,
    Gedan,
    Waki,
    Kasumi,
    // Unarmed
    BoxingHighGuard,
    MuayThaiLongGuard,
    WrestlingStance,
}

/// <summary>Unified high-variety melee, draw/stow, striking, and grappling technique catalog (42 techniques).</summary>
public enum CombatTechniqueKind : byte
{
    None,
    // Universal Nameless Base Moves (zero familiarity penalty!)
    NamelessChop,
    NamelessRising,
    NamelessSweep,
    NamelessThrust,
    NamelessHaymaker,
    // Western Longsword (Liechtenauer / Fiore + 5 Meisterhau & Mordhau!)
    Zornhau,       // Diagonal downward wrath cleave (right shoulder -> left hip)
    Unterhau,      // Diagonal rising cut (hip -> opposite shoulder)
    Mittelhau,     // Horizontal waist/neck sweep
    Stich,         // Longpoint centerline thrust (Langort)
    PommelStrike,  // Close-range pommel jolt
    Zwerchhau,     // Helicopter / thwart high horizontal short-edge cut (thumb-grip)
    Krumphau,      // Crooked diagonal beat-cut crossing forearms
    Schielhau,     // Squinting short-edge overhead plunge stepping off-line
    Scheitelhau,   // High vertical scalp-splitting cleave
    Mordhau,       // Murder-stroke: inverted blade grip smashing with crossguard/pommel!
    // Eastern Kenjutsu / Iaido
    ShomenUchi,    // Vertical overhead cleave (Jodan -> center)
    Kesagiri,      // Steep 45-deg diagonal torso cut
    GyakuKesa,     // Reverse rising diagonal cut
    Suihei,        // Level horizontal cut
    Tsuki,         // Explosive straight throat thrust (Chudan)
    Nukitsuke,     // Iaido explosive one-hand draw-cut with saya-biki
    KoteUchi,      // Lightning snap cut onto opponent's forearm/wrist
    DoUchi,        // Low hip-dropped sweeping torso/rib cut
    Kiriage,       // Explosive rising upward centerline draw-cut
    KatateTsuki,   // Extended one-handed lunging throat thrust
    // Unarmed Striking (Boxing / Muay Thai)
    Jab,
    Cross,
    LeadHook,
    Uppercut,
    OverhandRight,    // Ducking looping right bomb
    BodyHook,         // Tight dipping liver rip
    SpinningBackfist, // 360-deg spinning backfist whip
    ElbowSlash,       // Horizontal slashing elbow
    SpinningElbow,    // 180-deg reverse spinning elbow
    ClinchKnee,       // Thai plum collar-tie knee
    FlyingKnee,       // Explosive leaping knee strike
    TeepPushKick,     // Front push kick
    RoundhouseKick,   // High Muay Thai shin roundhouse
    LowCalfKick,      // Chopping inside/outside thigh/calf kick
    SpinningBackKick, // Rotational rear horse/back thrust kick
    // Grappling & Clinch (Muay Thai / Judo / Ringen)
    CollarTieClinch,
    UnderhookClinch,
    HipThrowOGoshi,        // Major hip throw
    ShoulderThrowSeoiNage, // Deep dropping shoulder throw (Ippon Seoi Nage)
    OsotoGari,             // Major outer leg reap driving backward
    FootSweepDeAshi,       // Advancing foot sweep (De-Ashi-Barai)
    DoubleLegTakedown,     // Deep penetration-step wrestling shoot
    ArmDrag,               // 2-on-1 cross-body arm drag
    ClinchShove,
    WeaponStripDisarm,
    // Draw & Stow
    DrawWeapon,
    StowWeapon,
}

/// <summary>
/// Formal biomechanical derivation of a specialized school from the universal <see cref="SwordSchool.Nameless"/>
/// / <see cref="UnarmedSchool.Nameless"/> foundation, plus its learning difficulty for unfamiliar-style cost scaling.
/// </summary>
public readonly record struct CombatStyleDerivation(
    string MovesetId,
    bool IsNamelessBase,
    float PelvisYawDeltaDeg,
    float PelvisDropDeltaM,
    float SpinePitchDeltaDeg,
    float StanceWidthDeltaM,
    float Difficulty);

/// <summary>
/// Gameplay &amp; biomechanical penalties incurred when attempting a specialized moveset without knowing it.
/// <see cref="SwordSchool.Nameless"/> / <see cref="UnarmedSchool.Nameless"/> always yield <see cref="Mastered"/> (zero penalty).
/// </summary>
public readonly record struct StyleFamiliarityCost(
    float Familiarity,
    float WindupMult,
    float RecoveryMult,
    float DamageMult,
    float StaminaMult,
    int AttackRollPenalty,
    int DefenseRollPenalty,
    float FormSloppiness)
{
    public static readonly StyleFamiliarityCost Mastered = new(1f, 1f, 1f, 1f, 1f, 0, 0, 0f);
}

/// <summary>Explicit timing, limb, and damage parameters for a single procedural combat technique.</summary>
public readonly record struct CombatTechniqueSpec(
    CombatTechniqueKind Kind,
    AttackLimb Limb,
    AttackHeight Height,
    float WindupSec,
    float ActiveSec,
    float RecoverySec,
    float DamageScale,
    float BalancePush,
    bool UsesBlade,
    bool IsClinchMove,
    CombatGuardKind FollowGuard);

/// <summary>
/// Explicit, unified combat style resolver: derives every Western, Eastern, Boxing/Muay Thai, and Judo/Ringen
/// moveset from the universal Nameless stance, resolves high-variety directional/combo techniques, and computes
/// familiarity costs when using unfamiliar styles.
/// </summary>
public static class CombatStyleCatalog
{
    public static CombatStyleDerivation DerivationOf(SwordSchool school) => school switch
    {
        SwordSchool.Nameless         => new("Sword_Nameless",         true,    0f,  0.00f,  0f,  0.00f, 0.0f),
        SwordSchool.WesternLongsword => new("Sword_WesternLongsword", false, -18f, -0.04f, +4f, +0.03f, 1.0f),
        SwordSchool.EasternKenjutsu  => new("Sword_EasternKenjutsu",  false, +12f, -0.01f, -3f, -0.01f, 1.0f),
        _                            => new("Sword_Nameless",         true,    0f,  0.00f,  0f,  0.00f, 0.0f),
    };

    public static CombatStyleDerivation DerivationOf(UnarmedSchool school) => school switch
    {
        UnarmedSchool.Nameless       => new("Unarmed_Nameless",       true,    0f,  0.00f,  0f,  0.00f, 0.0f),
        UnarmedSchool.BoxingMuayThai => new("Unarmed_BoxingMuayThai", false, -14f, -0.02f, +2f, +0.02f, 0.9f),
        UnarmedSchool.JudoRingen     => new("Unarmed_JudoRingen",     false,  -6f, -0.10f, +10f,+0.06f, 1.0f),
        _                            => new("Unarmed_Nameless",       true,    0f,  0.00f,  0f,  0.00f, 0.0f),
    };

    /// <summary>
    /// Computes speed, recovery, damage efficiency, stamina exertion, combat roll penalty, and posture sloppiness
    /// for a given style familiarity (0 = completely untrained, 1 = mastered). Nameless base stances always return zero cost.
    /// </summary>
    public static StyleFamiliarityCost ComputeFamiliarityCost(float familiarity, CombatStyleDerivation derivation)
    {
        if (derivation.IsNamelessBase) return StyleFamiliarityCost.Mastered;
        float fam = Math.Clamp(familiarity, 0f, 1f);
        float gap = (1f - fam) * Math.Clamp(derivation.Difficulty, 0.25f, 1.5f);
        if (gap <= 1e-4f) return StyleFamiliarityCost.Mastered;
        // Nonlinear curve: novices drop the worst clumsiness fast while true mastery takes dedicated practice!
        float slump = gap * (0.65f + 0.35f * gap);
        return new StyleFamiliarityCost(
            Familiarity: fam,
            WindupMult: 1f + 0.32f * slump,
            RecoveryMult: 1f + 0.38f * slump,
            DamageMult: Math.Clamp(1f - 0.28f * slump, 0.65f, 1f),
            StaminaMult: 1f + 0.55f * slump,
            AttackRollPenalty: -(int)MathF.Round(3f * slump),
            DefenseRollPenalty: -(int)MathF.Round(2f * slump),
            FormSloppiness: Math.Clamp(slump, 0f, 1f));
    }

    public static CombatGuardKind DefaultGuard(SwordSchool sword, UnarmedSchool unarmed, WeaponGripStyle grip, bool armed)
    {
        if (!armed)
        {
            return unarmed switch
            {
                UnarmedSchool.JudoRingen => CombatGuardKind.WrestlingStance,
                UnarmedSchool.BoxingMuayThai => CombatGuardKind.BoxingHighGuard,
                _ => CombatGuardKind.NamelessUnarmed,
            };
        }
        if (grip == WeaponGripStyle.HalfSword)
            return CombatGuardKind.HalfSwordGuard;
        return sword switch
        {
            SwordSchool.EasternKenjutsu => CombatGuardKind.Chudan,
            SwordSchool.WesternLongsword => CombatGuardKind.Pflug,
            _ => CombatGuardKind.NamelessArmed,
        };
    }

    /// <summary>Selects a tactical guard posture from style, grip, and aim pitch (high / mid / low line).</summary>
    public static CombatGuardKind GuardForLine(SwordSchool sword, UnarmedSchool unarmed, WeaponGripStyle grip, bool armed, float aimPitchRad, bool aggressive)
    {
        if (!armed)
        {
            if (unarmed == UnarmedSchool.Nameless) return CombatGuardKind.NamelessUnarmed;
            return unarmed == UnarmedSchool.JudoRingen
                ? CombatGuardKind.WrestlingStance
                : (aimPitchRad > 0.12f ? CombatGuardKind.BoxingHighGuard : CombatGuardKind.MuayThaiLongGuard);
        }
        if (grip == WeaponGripStyle.HalfSword)
            return CombatGuardKind.HalfSwordGuard;

        if (sword == SwordSchool.Nameless)
            return CombatGuardKind.NamelessArmed;

        if (sword == SwordSchool.EasternKenjutsu)
        {
            if (aimPitchRad > 0.34f) return aggressive ? CombatGuardKind.Jodan : CombatGuardKind.Kasumi;
            if (aimPitchRad > 0.16f) return CombatGuardKind.Hasso;
            if (aimPitchRad < -0.22f) return aggressive ? CombatGuardKind.Waki : CombatGuardKind.Gedan;
            return CombatGuardKind.Chudan;
        }
        else
        {
            if (aimPitchRad > 0.34f) return aggressive ? CombatGuardKind.VomTag : CombatGuardKind.Kron;
            if (aimPitchRad > 0.16f) return CombatGuardKind.Ochs;
            if (aimPitchRad < -0.32f) return aggressive ? CombatGuardKind.Nebenhut : CombatGuardKind.Schrankhut;
            if (aimPitchRad < -0.16f) return CombatGuardKind.Alber;
            return CombatGuardKind.Pflug;
        }
    }

    /// <summary>Resolves the next high-variety procedural technique from style loadout, armed state, directional input, combo step, and clinch state.</summary>
    public static CombatTechniqueSpec ResolveTechnique(
        SwordSchool sword,
        UnarmedSchool unarmed,
        WeaponGripStyle grip,
        bool armed,
        MoveDirection dir,
        bool heavy,
        bool inClinch,
        int comboIndex)
    {
        if (inClinch)
        {
            if (dir == MoveDirection.Back) return SpecOf(CombatTechniqueKind.ClinchShove);
            if (unarmed == UnarmedSchool.JudoRingen)
            {
                if (dir == MoveDirection.Left) return SpecOf(heavy ? CombatTechniqueKind.ShoulderThrowSeoiNage : CombatTechniqueKind.HipThrowOGoshi);
                if (dir == MoveDirection.Right) return SpecOf(heavy ? CombatTechniqueKind.OsotoGari : CombatTechniqueKind.ArmDrag);
                if (dir == MoveDirection.Forward) return SpecOf(heavy ? CombatTechniqueKind.DoubleLegTakedown : CombatTechniqueKind.FootSweepDeAshi);
                return SpecOf(heavy ? CombatTechniqueKind.HipThrowOGoshi : CombatTechniqueKind.FootSweepDeAshi);
            }
            if (armed) return SpecOf(grip == WeaponGripStyle.HalfSword ? CombatTechniqueKind.Mordhau : CombatTechniqueKind.PommelStrike);
            if (dir is MoveDirection.Left or MoveDirection.Right || heavy)
                return SpecOf(unarmed == UnarmedSchool.BoxingMuayThai ? CombatTechniqueKind.ClinchKnee : CombatTechniqueKind.HipThrowOGoshi);
            return SpecOf(dir == MoveDirection.Forward ? CombatTechniqueKind.ClinchKnee : CombatTechniqueKind.ClinchShove);
        }

        if (armed)
        {
            if (sword == SwordSchool.Nameless)
            {
                if (dir == MoveDirection.Forward) return SpecOf(CombatTechniqueKind.NamelessThrust);
                if (dir == MoveDirection.Back) return SpecOf(CombatTechniqueKind.NamelessRising);
                if (dir is MoveDirection.Left or MoveDirection.Right) return SpecOf(CombatTechniqueKind.NamelessSweep);
                return SpecOf(heavy ? CombatTechniqueKind.NamelessChop : ((comboIndex % 3) switch
                {
                    0 => CombatTechniqueKind.NamelessChop,
                    1 => CombatTechniqueKind.NamelessSweep,
                    _ => CombatTechniqueKind.NamelessRising,
                }));
            }

            if (sword == SwordSchool.EasternKenjutsu)
            {
                if (dir == MoveDirection.Forward) return SpecOf(grip == WeaponGripStyle.OneHanded || heavy ? CombatTechniqueKind.KatateTsuki : CombatTechniqueKind.Tsuki);
                if (dir == MoveDirection.Back) return SpecOf(heavy ? CombatTechniqueKind.Kiriage : CombatTechniqueKind.GyakuKesa);
                if (dir == MoveDirection.Left) return SpecOf(heavy ? CombatTechniqueKind.DoUchi : CombatTechniqueKind.Suihei);
                if (dir == MoveDirection.Right) return SpecOf(heavy ? CombatTechniqueKind.Kesagiri : CombatTechniqueKind.KoteUchi);
                if (heavy) return SpecOf((comboIndex % 2) == 0 ? CombatTechniqueKind.ShomenUchi : CombatTechniqueKind.DoUchi);
                return SpecOf((comboIndex % 5) switch
                {
                    0 => CombatTechniqueKind.Kesagiri,
                    1 => CombatTechniqueKind.KoteUchi,
                    2 => CombatTechniqueKind.GyakuKesa,
                    3 => CombatTechniqueKind.DoUchi,
                    _ => CombatTechniqueKind.ShomenUchi,
                });
            }
            else
            {
                // Western Longsword (Liechtenauer / Fiore + 5 Meisterhau & Mordhau!)
                if (grip == WeaponGripStyle.HalfSword)
                    return SpecOf(heavy ? CombatTechniqueKind.Mordhau : CombatTechniqueKind.Stich);
                if (dir == MoveDirection.Forward) return SpecOf(heavy ? CombatTechniqueKind.Scheitelhau : CombatTechniqueKind.Stich);
                if (dir == MoveDirection.Back) return SpecOf(heavy ? CombatTechniqueKind.Krumphau : CombatTechniqueKind.Unterhau);
                if (dir == MoveDirection.Left) return SpecOf(heavy ? CombatTechniqueKind.Zwerchhau : CombatTechniqueKind.Mittelhau);
                if (dir == MoveDirection.Right) return SpecOf(heavy ? CombatTechniqueKind.Schielhau : CombatTechniqueKind.Zornhau);
                if (heavy) return SpecOf((comboIndex % 3) switch
                {
                    0 => CombatTechniqueKind.Zornhau,
                    1 => CombatTechniqueKind.Zwerchhau,
                    _ => CombatTechniqueKind.Scheitelhau,
                });
                return SpecOf((comboIndex % 6) switch
                {
                    0 => CombatTechniqueKind.Zornhau,
                    1 => CombatTechniqueKind.Unterhau,
                    2 => CombatTechniqueKind.Zwerchhau,
                    3 => CombatTechniqueKind.Mittelhau,
                    4 => CombatTechniqueKind.Krumphau,
                    _ => CombatTechniqueKind.Schielhau,
                });
            }
        }

        // Unarmed Nameless vs Boxing/Muay Thai vs Judo/Ringen!
        if (unarmed == UnarmedSchool.Nameless)
        {
            if (heavy) return SpecOf(dir == MoveDirection.Forward ? CombatTechniqueKind.TeepPushKick : CombatTechniqueKind.NamelessHaymaker);
            return SpecOf((comboIndex % 3) switch
            {
                0 => CombatTechniqueKind.Jab,
                1 => CombatTechniqueKind.Cross,
                _ => CombatTechniqueKind.NamelessHaymaker,
            });
        }

        if (unarmed == UnarmedSchool.JudoRingen)
        {
            if (heavy)
            {
                if (dir == MoveDirection.Forward) return SpecOf(CombatTechniqueKind.DoubleLegTakedown);
                if (dir == MoveDirection.Back) return SpecOf(CombatTechniqueKind.OsotoGari);
                if (dir == MoveDirection.Left) return SpecOf(CombatTechniqueKind.ShoulderThrowSeoiNage);
                if (dir == MoveDirection.Right) return SpecOf(CombatTechniqueKind.HipThrowOGoshi);
                return SpecOf((comboIndex % 2) == 0 ? CombatTechniqueKind.HipThrowOGoshi : CombatTechniqueKind.OsotoGari);
            }
            if (dir == MoveDirection.Forward) return SpecOf(CombatTechniqueKind.ArmDrag);
            if (dir is MoveDirection.Left or MoveDirection.Right) return SpecOf(CombatTechniqueKind.FootSweepDeAshi);
            return SpecOf((comboIndex % 3) switch
            {
                0 => CombatTechniqueKind.ArmDrag,
                1 => CombatTechniqueKind.FootSweepDeAshi,
                _ => CombatTechniqueKind.Cross,
            });
        }

        // Boxing & Muay Thai high-variety striking!
        if (heavy)
        {
            if (dir == MoveDirection.Forward) return SpecOf((comboIndex % 2) == 0 ? CombatTechniqueKind.FlyingKnee : CombatTechniqueKind.TeepPushKick);
            if (dir == MoveDirection.Back) return SpecOf(CombatTechniqueKind.SpinningBackKick);
            if (dir == MoveDirection.Left) return SpecOf(CombatTechniqueKind.RoundhouseKick);
            if (dir == MoveDirection.Right) return SpecOf(CombatTechniqueKind.OverhandRight);
            return SpecOf((comboIndex % 4) switch
            {
                0 => CombatTechniqueKind.RoundhouseKick,
                1 => CombatTechniqueKind.OverhandRight,
                2 => CombatTechniqueKind.SpinningElbow,
                _ => CombatTechniqueKind.SpinningBackKick,
            });
        }
        if (dir == MoveDirection.Forward) return SpecOf(CombatTechniqueKind.Cross);
        if (dir == MoveDirection.Back) return SpecOf(CombatTechniqueKind.Uppercut);
        if (dir == MoveDirection.Left) return SpecOf(CombatTechniqueKind.LeadHook);
        if (dir == MoveDirection.Right) return SpecOf((comboIndex % 2) == 0 ? CombatTechniqueKind.LowCalfKick : CombatTechniqueKind.BodyHook);
        return SpecOf((comboIndex % 6) switch
        {
            0 => CombatTechniqueKind.Jab,
            1 => CombatTechniqueKind.Cross,
            2 => CombatTechniqueKind.LeadHook,
            3 => CombatTechniqueKind.BodyHook,
            4 => CombatTechniqueKind.LowCalfKick,
            _ => CombatTechniqueKind.SpinningBackfist,
        });
    }

    public static CombatTechniqueSpec SpecOf(CombatTechniqueKind kind) => kind switch
    {
        // Universal Nameless Foundation
        CombatTechniqueKind.NamelessChop     => new(kind, AttackLimb.HandR, AttackHeight.High, 0.18f, 0.16f, 0.24f, 1.00f, 1.8f, true,  false, CombatGuardKind.NamelessArmed),
        CombatTechniqueKind.NamelessRising   => new(kind, AttackLimb.HandR, AttackHeight.Low,  0.17f, 0.15f, 0.23f, 0.95f, 1.6f, true,  false, CombatGuardKind.NamelessArmed),
        CombatTechniqueKind.NamelessSweep    => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.17f, 0.15f, 0.23f, 0.98f, 1.7f, true,  false, CombatGuardKind.NamelessArmed),
        CombatTechniqueKind.NamelessThrust   => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.15f, 0.14f, 0.21f, 1.00f, 1.5f, true,  false, CombatGuardKind.NamelessArmed),
        CombatTechniqueKind.NamelessHaymaker => new(kind, AttackLimb.HandR, AttackHeight.High, 0.18f, 0.14f, 0.24f, 1.15f, 2.2f, false, false, CombatGuardKind.NamelessUnarmed),
        // Western Longsword
        CombatTechniqueKind.Zornhau          => new(kind, AttackLimb.HandR, AttackHeight.High, 0.19f, 0.16f, 0.24f, 1.25f, 2.2f, true,  false, CombatGuardKind.Pflug),
        CombatTechniqueKind.Unterhau         => new(kind, AttackLimb.HandR, AttackHeight.Low,  0.17f, 0.15f, 0.22f, 1.05f, 1.8f, true,  false, CombatGuardKind.Ochs),
        CombatTechniqueKind.Mittelhau        => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.16f, 0.15f, 0.22f, 1.10f, 1.9f, true,  false, CombatGuardKind.Pflug),
        CombatTechniqueKind.Stich            => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.14f, 0.14f, 0.20f, 1.15f, 1.6f, true,  false, CombatGuardKind.Ochs),
        CombatTechniqueKind.PommelStrike     => new(kind, AttackLimb.HandR, AttackHeight.High, 0.12f, 0.12f, 0.18f, 0.85f, 2.6f, true,  true,  CombatGuardKind.HalfSwordGuard),
        CombatTechniqueKind.Zwerchhau        => new(kind, AttackLimb.HandR, AttackHeight.High, 0.15f, 0.14f, 0.21f, 1.18f, 2.0f, true,  false, CombatGuardKind.Ochs),
        CombatTechniqueKind.Krumphau         => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.16f, 0.14f, 0.22f, 1.12f, 2.3f, true,  false, CombatGuardKind.Schrankhut),
        CombatTechniqueKind.Schielhau        => new(kind, AttackLimb.HandR, AttackHeight.High, 0.17f, 0.15f, 0.22f, 1.22f, 2.1f, true,  false, CombatGuardKind.Pflug),
        CombatTechniqueKind.Scheitelhau      => new(kind, AttackLimb.HandR, AttackHeight.High, 0.18f, 0.15f, 0.23f, 1.28f, 2.2f, true,  false, CombatGuardKind.Alber),
        CombatTechniqueKind.Mordhau          => new(kind, AttackLimb.HandR, AttackHeight.High, 0.22f, 0.16f, 0.28f, 1.40f, 3.4f, true,  false, CombatGuardKind.HalfSwordGuard),
        // Eastern Kenjutsu / Iaido
        CombatTechniqueKind.ShomenUchi       => new(kind, AttackLimb.HandR, AttackHeight.High, 0.18f, 0.14f, 0.22f, 1.30f, 2.3f, true,  false, CombatGuardKind.Chudan),
        CombatTechniqueKind.Kesagiri         => new(kind, AttackLimb.HandR, AttackHeight.High, 0.16f, 0.14f, 0.21f, 1.20f, 2.0f, true,  false, CombatGuardKind.Gedan),
        CombatTechniqueKind.GyakuKesa        => new(kind, AttackLimb.HandR, AttackHeight.Low,  0.16f, 0.14f, 0.21f, 1.08f, 1.8f, true,  false, CombatGuardKind.Hasso),
        CombatTechniqueKind.Suihei           => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.15f, 0.14f, 0.20f, 1.12f, 1.9f, true,  false, CombatGuardKind.Chudan),
        CombatTechniqueKind.Tsuki            => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.12f, 0.13f, 0.19f, 1.22f, 1.7f, true,  false, CombatGuardKind.Chudan),
        CombatTechniqueKind.Nukitsuke        => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.16f, 0.18f, 0.26f, 1.35f, 2.1f, true,  false, CombatGuardKind.Chudan),
        CombatTechniqueKind.KoteUchi         => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.11f, 0.11f, 0.16f, 0.92f, 1.4f, true,  false, CombatGuardKind.Chudan),
        CombatTechniqueKind.DoUchi           => new(kind, AttackLimb.HandR, AttackHeight.Low,  0.16f, 0.15f, 0.22f, 1.24f, 2.2f, true,  false, CombatGuardKind.Waki),
        CombatTechniqueKind.Kiriage          => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.15f, 0.14f, 0.20f, 1.14f, 1.8f, true,  false, CombatGuardKind.Jodan),
        CombatTechniqueKind.KatateTsuki      => new(kind, AttackLimb.HandR, AttackHeight.High, 0.13f, 0.15f, 0.22f, 1.26f, 1.9f, true,  false, CombatGuardKind.Chudan),
        // Unarmed Striking
        CombatTechniqueKind.Jab              => new(kind, AttackLimb.HandL, AttackHeight.High, 0.09f, 0.10f, 0.14f, 0.75f, 1.1f, false, false, CombatGuardKind.BoxingHighGuard),
        CombatTechniqueKind.Cross            => new(kind, AttackLimb.HandR, AttackHeight.High, 0.13f, 0.12f, 0.18f, 1.15f, 1.9f, false, false, CombatGuardKind.BoxingHighGuard),
        CombatTechniqueKind.LeadHook         => new(kind, AttackLimb.HandL, AttackHeight.High, 0.14f, 0.12f, 0.19f, 1.18f, 2.1f, false, false, CombatGuardKind.BoxingHighGuard),
        CombatTechniqueKind.Uppercut         => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.14f, 0.13f, 0.20f, 1.20f, 2.2f, false, false, CombatGuardKind.BoxingHighGuard),
        CombatTechniqueKind.OverhandRight    => new(kind, AttackLimb.HandR, AttackHeight.High, 0.18f, 0.14f, 0.24f, 1.38f, 2.6f, false, false, CombatGuardKind.BoxingHighGuard),
        CombatTechniqueKind.BodyHook         => new(kind, AttackLimb.HandL, AttackHeight.Mid,  0.13f, 0.12f, 0.18f, 1.16f, 2.0f, false, false, CombatGuardKind.BoxingHighGuard),
        CombatTechniqueKind.SpinningBackfist => new(kind, AttackLimb.HandR, AttackHeight.High, 0.19f, 0.14f, 0.25f, 1.28f, 2.3f, false, false, CombatGuardKind.MuayThaiLongGuard),
        CombatTechniqueKind.ElbowSlash       => new(kind, AttackLimb.ElbowR,AttackHeight.High, 0.11f, 0.11f, 0.17f, 1.12f, 1.8f, false, false, CombatGuardKind.MuayThaiLongGuard),
        CombatTechniqueKind.SpinningElbow    => new(kind, AttackLimb.ElbowR,AttackHeight.High, 0.17f, 0.13f, 0.23f, 1.34f, 2.5f, false, false, CombatGuardKind.MuayThaiLongGuard),
        CombatTechniqueKind.ClinchKnee       => new(kind, AttackLimb.KneeR, AttackHeight.Mid,  0.13f, 0.14f, 0.20f, 1.25f, 2.4f, false, true,  CombatGuardKind.MuayThaiLongGuard),
        CombatTechniqueKind.FlyingKnee       => new(kind, AttackLimb.KneeR, AttackHeight.High, 0.20f, 0.18f, 0.28f, 1.55f, 3.6f, false, false, CombatGuardKind.MuayThaiLongGuard),
        CombatTechniqueKind.TeepPushKick     => new(kind, AttackLimb.FootL, AttackHeight.Mid,  0.14f, 0.15f, 0.22f, 0.95f, 3.2f, false, false, CombatGuardKind.MuayThaiLongGuard),
        CombatTechniqueKind.RoundhouseKick   => new(kind, AttackLimb.FootR, AttackHeight.High, 0.18f, 0.16f, 0.26f, 1.45f, 3.0f, false, false, CombatGuardKind.MuayThaiLongGuard),
        CombatTechniqueKind.LowCalfKick      => new(kind, AttackLimb.FootR, AttackHeight.Low,  0.14f, 0.14f, 0.21f, 1.15f, 2.4f, false, false, CombatGuardKind.MuayThaiLongGuard),
        CombatTechniqueKind.SpinningBackKick => new(kind, AttackLimb.FootR, AttackHeight.Mid,  0.20f, 0.16f, 0.27f, 1.52f, 3.8f, false, false, CombatGuardKind.MuayThaiLongGuard),
        // Grappling & Clinch
        CombatTechniqueKind.CollarTieClinch       => new(kind, AttackLimb.HandR, AttackHeight.High, 0.16f, 0.20f, 0.18f, 0.0f, 1.5f, false, true, CombatGuardKind.WrestlingStance),
        CombatTechniqueKind.UnderhookClinch       => new(kind, AttackLimb.HandL, AttackHeight.Mid,  0.16f, 0.20f, 0.18f, 0.0f, 1.6f, false, true, CombatGuardKind.WrestlingStance),
        CombatTechniqueKind.HipThrowOGoshi        => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.22f, 0.26f, 0.30f, 0.6f, 4.5f, false, true, CombatGuardKind.WrestlingStance),
        CombatTechniqueKind.ShoulderThrowSeoiNage => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.22f, 0.26f, 0.30f, 0.7f, 4.8f, false, true, CombatGuardKind.WrestlingStance),
        CombatTechniqueKind.OsotoGari             => new(kind, AttackLimb.FootR, AttackHeight.Low,  0.18f, 0.22f, 0.26f, 0.6f, 4.2f, false, true, CombatGuardKind.WrestlingStance),
        CombatTechniqueKind.FootSweepDeAshi       => new(kind, AttackLimb.FootR, AttackHeight.Low,  0.14f, 0.18f, 0.22f, 0.5f, 3.4f, false, true, CombatGuardKind.WrestlingStance),
        CombatTechniqueKind.DoubleLegTakedown     => new(kind, AttackLimb.HandR, AttackHeight.Low,  0.18f, 0.24f, 0.28f, 0.5f, 4.6f, false, true, CombatGuardKind.WrestlingStance),
        CombatTechniqueKind.ArmDrag               => new(kind, AttackLimb.HandL, AttackHeight.Mid,  0.12f, 0.16f, 0.18f, 0.2f, 2.4f, false, true, CombatGuardKind.WrestlingStance),
        CombatTechniqueKind.ClinchShove           => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.10f, 0.14f, 0.18f, 0.3f, 3.0f, false, true, CombatGuardKind.NamelessUnarmed),
        CombatTechniqueKind.WeaponStripDisarm     => new(kind, AttackLimb.HandL, AttackHeight.Mid,  0.14f, 0.18f, 0.22f, 0.0f, 2.0f, false, true, CombatGuardKind.WrestlingStance),
        // Draw & Stow
        CombatTechniqueKind.DrawWeapon       => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.15f, 0.25f, 0.18f, 0.0f, 0.0f, true,  false, CombatGuardKind.NamelessArmed),
        CombatTechniqueKind.StowWeapon       => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.18f, 0.24f, 0.16f, 0.0f, 0.0f, true,  false, CombatGuardKind.NamelessUnarmed),
        _                                    => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.14f, 0.14f, 0.20f, 1.0f, 1.5f, false, false, CombatGuardKind.NamelessUnarmed),
    };
}
