using Asswipe.Shared.Combat;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Explicit, mix-and-match combat style configuration and runtime posture state (<c>- type: CombatStyle</c>).
/// Replaces legacy static combat pose graphs with one unified pure-procedural style system supporting Western Longsword,
/// Eastern Kenjutsu/Iaido, Boxing/Muay Thai, Judo/Ringen grappling, and live grip/draw style switching.
/// </summary>
public struct CombatStyleComponent : IComponent
{
    public SwordSchool SwordStyle = SwordSchool.WesternLongsword;
    public UnarmedSchool UnarmedStyle = UnarmedSchool.BoxingMuayThai;
    public WeaponGripStyle GripStyle = WeaponGripStyle.TwoHanded;
    public WeaponDrawStyle DrawStyle = WeaponDrawStyle.WesternCrossDraw;

    /// <summary>Live active guard posture (smoothly blended by ProceduralAnimationSystem.Combat).</summary>
    [YamlIgnore] public CombatGuardKind ActiveGuard = CombatGuardKind.Pflug;
    /// <summary>Active procedural melee, draw/stow, or clinch technique.</summary>
    [YamlIgnore] public CombatTechniqueKind ActiveTechnique = CombatTechniqueKind.None;
    /// <summary>Normalized 0..1 phase across the current technique (0..0.33 windup, 0.33..0.68 active strike, 0.68..1.0 recovery).</summary>
    [YamlIgnore] public float TechniquePhase;
    /// <summary>Smooth 0..1 combat stance weight (rises when armed, squared up, blocking, attacking, or clinching).</summary>
    [YamlIgnore] public float StanceWeight;
    /// <summary>Optional timed clinch animation overlay (driven by ClinchMoveSystem for O-Goshi, De-Ashi-Barai, Knee, Shove, Disarm).</summary>
    [YamlIgnore] public CombatTechniqueKind ClinchMove = CombatTechniqueKind.None;
    [YamlIgnore] public float ClinchMoveTime;
    [YamlIgnore] public float ClinchMoveDuration;
    /// <summary>When true (Procedural Motion Editor / capture harness), external preview controls guard/technique directly.</summary>
    [YamlIgnore] public bool PreviewOverride;
    [YamlIgnore] public bool PreviewArmed;

    public CombatStyleComponent() { }
}
