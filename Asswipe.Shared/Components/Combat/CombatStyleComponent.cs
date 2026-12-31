using Asswipe.Shared.Combat;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Explicit, mix-and-match combat style configuration, per-school mastery/familiarity, and runtime posture state
/// (<c>- type: CombatStyle</c>). Defaults to the universal <see cref="SwordSchool.Nameless"/> / <see cref="UnarmedSchool.Nameless"/>
/// foundation that all specialized schools derive from; attempting an unfamiliar style incurs speed, stamina, accuracy,
/// and form-sloppiness costs until practiced.
/// </summary>
public struct CombatStyleComponent : IComponent
{
    public SwordSchool SwordStyle = SwordSchool.Nameless;
    public UnarmedSchool UnarmedStyle = UnarmedSchool.Nameless;
    public WeaponGripStyle GripStyle = WeaponGripStyle.TwoHanded;
    public WeaponDrawStyle DrawStyle = WeaponDrawStyle.WesternCrossDraw;

    /// <summary>0..1 familiarity per specialized sword school (<see cref="SwordSchool.Nameless"/> is always 1.0).</summary>
    public float WesternSwordFamiliarity = 0f;
    public float EasternSwordFamiliarity = 0f;
    /// <summary>0..1 familiarity per specialized unarmed/grappling school (<see cref="UnarmedSchool.Nameless"/> is always 1.0).</summary>
    public float BoxingMuayThaiFamiliarity = 0f;
    public float JudoRingenFamiliarity = 0f;

    /// <summary>Live active guard posture (smoothly blended by ProceduralAnimationSystem.Combat).</summary>
    [YamlIgnore] public CombatGuardKind ActiveGuard = CombatGuardKind.NamelessArmed;
    /// <summary>Active procedural melee, draw/stow, or clinch technique.</summary>
    [YamlIgnore] public CombatTechniqueKind ActiveTechnique = CombatTechniqueKind.None;
    /// <summary>Normalized 0..1 phase across the current technique (0..0.34 windup, 0.34..0.68 active strike, 0.68..1.0 recovery).</summary>
    [YamlIgnore] public float TechniquePhase;
    /// <summary>Smooth 0..1 combat stance weight (rises when armed, squared up, blocking, attacking, or clinching).</summary>
    [YamlIgnore] public float StanceWeight;
    /// <summary>Optional timed clinch animation overlay (driven by ClinchMoveSystem for O-Goshi, Seoi-Nage, Osoto-Gari, De-Ashi-Barai, Knee, Shove, Disarm).</summary>
    [YamlIgnore] public CombatTechniqueKind ClinchMove = CombatTechniqueKind.None;
    [YamlIgnore] public float ClinchMoveTime;
    [YamlIgnore] public float ClinchMoveDuration;
    /// <summary>Last evaluated unfamiliar-style cost (read by combat actions, rolls, stamina, and procedural posture).</summary>
    [YamlIgnore] public StyleFamiliarityCost ActiveCost = StyleFamiliarityCost.Mastered;
    /// <summary>When true (Procedural Motion Editor / capture harness), external preview controls guard/technique directly.</summary>
    [YamlIgnore] public bool PreviewOverride;
    [YamlIgnore] public bool PreviewArmed;
    /// <summary>Optional familiarity override for previewing trained vs untrained form sloppiness (negative = use real familiarity).</summary>
    [YamlIgnore] public float PreviewFamiliarity = -1f;

    public CombatStyleComponent() { }

    public readonly float FamiliarityOf(SwordSchool school) => school switch
    {
        SwordSchool.Nameless => 1f,
        SwordSchool.WesternLongsword => Math.Clamp(WesternSwordFamiliarity, 0f, 1f),
        SwordSchool.EasternKenjutsu => Math.Clamp(EasternSwordFamiliarity, 0f, 1f),
        _ => 1f,
    };

    public readonly float FamiliarityOf(UnarmedSchool school) => school switch
    {
        UnarmedSchool.Nameless => 1f,
        UnarmedSchool.BoxingMuayThai => Math.Clamp(BoxingMuayThaiFamiliarity, 0f, 1f),
        UnarmedSchool.JudoRingen => Math.Clamp(JudoRingenFamiliarity, 0f, 1f),
        _ => 1f,
    };

    public readonly StyleFamiliarityCost CurrentCost(bool armed)
    {
        if (armed)
            return CombatStyleCatalog.ComputeFamiliarityCost(FamiliarityOf(SwordStyle), CombatStyleCatalog.DerivationOf(SwordStyle));
        return CombatStyleCatalog.ComputeFamiliarityCost(FamiliarityOf(UnarmedStyle), CombatStyleCatalog.DerivationOf(UnarmedStyle));
    }

    /// <summary>Organically improves familiarity with the currently used school through real combat practice.</summary>
    public void RecordPractice(bool armed, float gain = 0.015f)
    {
        if (gain <= 0f) return;
        if (armed)
        {
            if (SwordStyle == SwordSchool.WesternLongsword) WesternSwordFamiliarity = Math.Clamp(WesternSwordFamiliarity + gain, 0f, 1f);
            else if (SwordStyle == SwordSchool.EasternKenjutsu) EasternSwordFamiliarity = Math.Clamp(EasternSwordFamiliarity + gain, 0f, 1f);
        }
        else
        {
            if (UnarmedStyle == UnarmedSchool.BoxingMuayThai) BoxingMuayThaiFamiliarity = Math.Clamp(BoxingMuayThaiFamiliarity + gain, 0f, 1f);
            else if (UnarmedStyle == UnarmedSchool.JudoRingen) JudoRingenFamiliarity = Math.Clamp(JudoRingenFamiliarity + gain, 0f, 1f);
        }
    }
}
