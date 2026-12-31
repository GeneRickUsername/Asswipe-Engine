using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Combat;

/// <summary>Swordsmanship tradition governing stance geometry, blade guards, and cutting mechanics.</summary>
public enum SwordSchool : byte
{
    /// <summary>Historical European Longsword (Liechtenauer / Fiore): bladed passing stance, lever grip, Vom Tag / Ochs / Pflug / Alber.</summary>
    WesternLongsword,
    /// <summary>Japanese Kenjutsu / Kendo / Iaido: squared upright suri-ashi stance, tenouchi grip, Chudan / Jodan / Hasso / Gedan / Waki.</summary>
    EasternKenjutsu,
}

/// <summary>Unarmed striking &amp; grappling tradition (freely mixable with any <see cref="SwordSchool"/>).</summary>
public enum UnarmedSchool : byte
{
    /// <summary>Boxing &amp; Muay Thai: high guard, crisp kinetic-chain jab/cross/hook, teep, shin roundhouse, Thai plum clinch knees.</summary>
    BoxingMuayThai,
    /// <summary>Judo &amp; German Ringen: low wrestling stance, underhook/collar-tie clinch, O-Goshi hip throw, De-Ashi-Barai foot sweep, weapon strips.</summary>
    JudoRingen,
}

/// <summary>Live weapon grip configuration (modifiable mid-fight for leverage, reach, or off-hand clinch access).</summary>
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

/// <summary>Explicit combat guard postures across Western Longsword, Eastern Kenjutsu, and Unarmed arts.</summary>
public enum CombatGuardKind : byte
{
    // Western HEMA Longsword (Liechtenauer Vier Leger + Half-Sword)
    VomTag,
    Ochs,
    Pflug,
    Alber,
    HalfSwordGuard,
    // Eastern Kenjutsu / Kendo (Go-ho-no-kamae)
    Chudan,
    Jodan,
    Hasso,
    Gedan,
    Waki,
    // Unarmed
    BoxingHighGuard,
    MuayThaiLongGuard,
    WrestlingStance,
}

/// <summary>Unified melee, draw/stow, and clinch technique catalog.</summary>
public enum CombatTechniqueKind : byte
{
    None,
    // Western Longsword
    Zornhau,       // Diagonal downward wrath cleave (right shoulder -> left hip)
    Unterhau,      // Diagonal rising cut (left/right hip -> opposite shoulder)
    Mittelhau,     // Horizontal waist/neck sweep
    Stich,         // Longpoint centerline thrust (Langort)
    PommelStrike,  // Close-range mordhau / pommel strike
    // Eastern Kenjutsu / Iaido
    ShomenUchi,    // Vertical overhead cleave (Jodan -> center)
    Kesagiri,      // Steep 45-deg diagonal torso cut
    GyakuKesa,     // Reverse rising diagonal cut
    Suihei,        // Level horizontal cut
    Tsuki,         // Explosive straight throat thrust (Chudan)
    Nukitsuke,     // Iaido explosive one-hand draw-cut with saya-biki
    // Unarmed Striking (Boxing / Muay Thai)
    Jab,
    Cross,
    LeadHook,
    Uppercut,
    ElbowSlash,
    ClinchKnee,
    TeepPushKick,
    RoundhouseKick,
    // Grappling & Clinch (Muay Thai / Judo / Ringen)
    CollarTieClinch,
    UnderhookClinch,
    HipThrowOGoshi,
    FootSweepDeAshi,
    ClinchShove,
    WeaponStripDisarm,
    // Draw & Stow
    DrawWeapon,
    StowWeapon,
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
/// Explicit, unified combat style resolver: maps any combination of <see cref="SwordSchool"/>, <see cref="UnarmedSchool"/>,
/// <see cref="WeaponGripStyle"/>, directional input, and clinch state to exact biomechanical techniques and guards.
/// </summary>
public static class CombatStyleCatalog
{
    public static CombatGuardKind DefaultGuard(SwordSchool sword, UnarmedSchool unarmed, WeaponGripStyle grip, bool armed)
    {
        if (!armed)
            return unarmed == UnarmedSchool.JudoRingen ? CombatGuardKind.WrestlingStance : CombatGuardKind.BoxingHighGuard;
        if (grip == WeaponGripStyle.HalfSword)
            return CombatGuardKind.HalfSwordGuard;
        return sword == SwordSchool.EasternKenjutsu ? CombatGuardKind.Chudan : CombatGuardKind.Pflug;
    }

    /// <summary>Selects a tactical guard posture from style, grip, and aim pitch (high / mid / low line).</summary>
    public static CombatGuardKind GuardForLine(SwordSchool sword, UnarmedSchool unarmed, WeaponGripStyle grip, bool armed, float aimPitchRad, bool aggressive)
    {
        if (!armed)
            return unarmed == UnarmedSchool.JudoRingen
                ? CombatGuardKind.WrestlingStance
                : (aimPitchRad > 0.12f ? CombatGuardKind.BoxingHighGuard : CombatGuardKind.MuayThaiLongGuard);
        if (grip == WeaponGripStyle.HalfSword)
            return CombatGuardKind.HalfSwordGuard;

        if (sword == SwordSchool.EasternKenjutsu)
        {
            if (aimPitchRad > 0.28f) return aggressive ? CombatGuardKind.Jodan : CombatGuardKind.Hasso;
            if (aimPitchRad < -0.22f) return aggressive ? CombatGuardKind.Waki : CombatGuardKind.Gedan;
            return CombatGuardKind.Chudan;
        }
        else
        {
            if (aimPitchRad > 0.28f) return aggressive ? CombatGuardKind.VomTag : CombatGuardKind.Ochs;
            if (aimPitchRad < -0.22f) return CombatGuardKind.Alber;
            return CombatGuardKind.Pflug;
        }
    }

    /// <summary>Resolves the next procedural technique from style loadout, armed state, directional input, combo step, and clinch state.</summary>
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
            if (dir is MoveDirection.Left or MoveDirection.Right || heavy)
                return SpecOf(unarmed == UnarmedSchool.JudoRingen ? CombatTechniqueKind.HipThrowOGoshi : CombatTechniqueKind.ClinchKnee);
            if (armed) return SpecOf(CombatTechniqueKind.PommelStrike);
            return SpecOf(dir == MoveDirection.Forward ? CombatTechniqueKind.ClinchKnee : CombatTechniqueKind.FootSweepDeAshi);
        }

        if (armed)
        {
            if (sword == SwordSchool.EasternKenjutsu)
            {
                if (dir == MoveDirection.Forward) return SpecOf(CombatTechniqueKind.Tsuki);
                if (dir == MoveDirection.Back) return SpecOf(CombatTechniqueKind.GyakuKesa);
                if (dir is MoveDirection.Left or MoveDirection.Right) return SpecOf(heavy ? CombatTechniqueKind.Kesagiri : CombatTechniqueKind.Suihei);
                if (heavy) return SpecOf(CombatTechniqueKind.ShomenUchi);
                return SpecOf((comboIndex % 3) switch
                {
                    0 => CombatTechniqueKind.Kesagiri,
                    1 => CombatTechniqueKind.GyakuKesa,
                    _ => CombatTechniqueKind.ShomenUchi,
                });
            }
            else
            {
                if (grip == WeaponGripStyle.HalfSword || dir == MoveDirection.Forward)
                    return SpecOf(CombatTechniqueKind.Stich);
                if (dir == MoveDirection.Back) return SpecOf(CombatTechniqueKind.Unterhau);
                if (dir is MoveDirection.Left or MoveDirection.Right) return SpecOf(CombatTechniqueKind.Mittelhau);
                if (heavy) return SpecOf(CombatTechniqueKind.Zornhau);
                return SpecOf((comboIndex % 3) switch
                {
                    0 => CombatTechniqueKind.Zornhau,
                    1 => CombatTechniqueKind.Unterhau,
                    _ => CombatTechniqueKind.Mittelhau,
                });
            }
        }

        // Unarmed mix-and-match striking (Boxing + Muay Thai + Judo/Ringen sweeps!)
        if (heavy)
        {
            if (dir == MoveDirection.Forward) return SpecOf(CombatTechniqueKind.TeepPushKick);
            if (dir is MoveDirection.Left or MoveDirection.Right) return SpecOf(CombatTechniqueKind.RoundhouseKick);
            if (dir == MoveDirection.Back) return SpecOf(CombatTechniqueKind.Uppercut);
            return SpecOf(unarmed == UnarmedSchool.JudoRingen ? CombatTechniqueKind.FootSweepDeAshi : CombatTechniqueKind.RoundhouseKick);
        }
        if (dir == MoveDirection.Forward) return SpecOf(CombatTechniqueKind.Cross);
        if (dir == MoveDirection.Back) return SpecOf(CombatTechniqueKind.Uppercut);
        if (dir is MoveDirection.Left or MoveDirection.Right) return SpecOf(CombatTechniqueKind.LeadHook);
        return SpecOf((comboIndex % 4) switch
        {
            0 => CombatTechniqueKind.Jab,
            1 => CombatTechniqueKind.Cross,
            2 => CombatTechniqueKind.LeadHook,
            _ => CombatTechniqueKind.ElbowSlash,
        });
    }

    public static CombatTechniqueSpec SpecOf(CombatTechniqueKind kind) => kind switch
    {
        // Western Longsword
        CombatTechniqueKind.Zornhau        => new(kind, AttackLimb.HandR, AttackHeight.High, 0.19f, 0.16f, 0.24f, 1.25f, 2.2f, true,  false, CombatGuardKind.Pflug),
        CombatTechniqueKind.Unterhau       => new(kind, AttackLimb.HandR, AttackHeight.Low,  0.17f, 0.15f, 0.22f, 1.05f, 1.8f, true,  false, CombatGuardKind.Ochs),
        CombatTechniqueKind.Mittelhau      => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.16f, 0.15f, 0.22f, 1.10f, 1.9f, true,  false, CombatGuardKind.Pflug),
        CombatTechniqueKind.Stich          => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.14f, 0.14f, 0.20f, 1.15f, 1.6f, true,  false, CombatGuardKind.Ochs),
        CombatTechniqueKind.PommelStrike   => new(kind, AttackLimb.HandR, AttackHeight.High, 0.12f, 0.12f, 0.18f, 0.85f, 2.6f, true,  true,  CombatGuardKind.HalfSwordGuard),
        // Eastern Kenjutsu / Iaido
        CombatTechniqueKind.ShomenUchi     => new(kind, AttackLimb.HandR, AttackHeight.High, 0.18f, 0.14f, 0.22f, 1.30f, 2.3f, true,  false, CombatGuardKind.Chudan),
        CombatTechniqueKind.Kesagiri       => new(kind, AttackLimb.HandR, AttackHeight.High, 0.16f, 0.14f, 0.21f, 1.20f, 2.0f, true,  false, CombatGuardKind.Gedan),
        CombatTechniqueKind.GyakuKesa      => new(kind, AttackLimb.HandR, AttackHeight.Low,  0.16f, 0.14f, 0.21f, 1.08f, 1.8f, true,  false, CombatGuardKind.Hasso),
        CombatTechniqueKind.Suihei         => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.15f, 0.14f, 0.20f, 1.12f, 1.9f, true,  false, CombatGuardKind.Chudan),
        CombatTechniqueKind.Tsuki          => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.12f, 0.13f, 0.19f, 1.22f, 1.7f, true,  false, CombatGuardKind.Chudan),
        CombatTechniqueKind.Nukitsuke      => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.16f, 0.18f, 0.26f, 1.35f, 2.1f, true,  false, CombatGuardKind.Chudan),
        // Unarmed Striking
        CombatTechniqueKind.Jab            => new(kind, AttackLimb.HandL, AttackHeight.High, 0.09f, 0.10f, 0.14f, 0.75f, 1.1f, false, false, CombatGuardKind.BoxingHighGuard),
        CombatTechniqueKind.Cross          => new(kind, AttackLimb.HandR, AttackHeight.High, 0.13f, 0.12f, 0.18f, 1.15f, 1.9f, false, false, CombatGuardKind.BoxingHighGuard),
        CombatTechniqueKind.LeadHook       => new(kind, AttackLimb.HandL, AttackHeight.High, 0.14f, 0.12f, 0.19f, 1.18f, 2.1f, false, false, CombatGuardKind.BoxingHighGuard),
        CombatTechniqueKind.Uppercut       => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.14f, 0.13f, 0.20f, 1.20f, 2.2f, false, false, CombatGuardKind.BoxingHighGuard),
        CombatTechniqueKind.ElbowSlash     => new(kind, AttackLimb.ElbowR,AttackHeight.High, 0.11f, 0.11f, 0.17f, 1.12f, 1.8f, false, false, CombatGuardKind.MuayThaiLongGuard),
        CombatTechniqueKind.ClinchKnee     => new(kind, AttackLimb.KneeR, AttackHeight.Mid,  0.13f, 0.14f, 0.20f, 1.25f, 2.4f, false, true,  CombatGuardKind.MuayThaiLongGuard),
        CombatTechniqueKind.TeepPushKick   => new(kind, AttackLimb.FootL, AttackHeight.Mid,  0.14f, 0.15f, 0.22f, 0.95f, 3.2f, false, false, CombatGuardKind.MuayThaiLongGuard),
        CombatTechniqueKind.RoundhouseKick => new(kind, AttackLimb.FootR, AttackHeight.High, 0.18f, 0.16f, 0.26f, 1.45f, 3.0f, false, false, CombatGuardKind.MuayThaiLongGuard),
        // Grappling & Clinch
        CombatTechniqueKind.CollarTieClinch   => new(kind, AttackLimb.HandR, AttackHeight.High, 0.16f, 0.20f, 0.18f, 0.0f, 1.5f, false, true, CombatGuardKind.WrestlingStance),
        CombatTechniqueKind.UnderhookClinch   => new(kind, AttackLimb.HandL, AttackHeight.Mid,  0.16f, 0.20f, 0.18f, 0.0f, 1.6f, false, true, CombatGuardKind.WrestlingStance),
        CombatTechniqueKind.HipThrowOGoshi    => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.22f, 0.26f, 0.30f, 0.6f, 4.5f, false, true, CombatGuardKind.WrestlingStance),
        CombatTechniqueKind.FootSweepDeAshi   => new(kind, AttackLimb.FootR, AttackHeight.Low,  0.14f, 0.18f, 0.22f, 0.5f, 3.4f, false, true, CombatGuardKind.WrestlingStance),
        CombatTechniqueKind.ClinchShove       => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.10f, 0.14f, 0.18f, 0.3f, 3.0f, false, true, CombatGuardKind.BoxingHighGuard),
        CombatTechniqueKind.WeaponStripDisarm => new(kind, AttackLimb.HandL, AttackHeight.Mid,  0.14f, 0.18f, 0.22f, 0.0f, 2.0f, false, true, CombatGuardKind.WrestlingStance),
        // Draw & Stow
        CombatTechniqueKind.DrawWeapon     => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.15f, 0.25f, 0.18f, 0.0f, 0.0f, true,  false, CombatGuardKind.Pflug),
        CombatTechniqueKind.StowWeapon     => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.18f, 0.24f, 0.16f, 0.0f, 0.0f, true,  false, CombatGuardKind.BoxingHighGuard),
        _                                  => new(kind, AttackLimb.HandR, AttackHeight.Mid,  0.14f, 0.14f, 0.20f, 1.0f, 1.5f, false, false, CombatGuardKind.BoxingHighGuard),
    };
}
