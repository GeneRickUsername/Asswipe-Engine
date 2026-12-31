namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Whether a character is up on its feet and fighting (authored in the entity prototype, <c>- type: CombatPostureConfig</c>):
/// the head height and trunk tilt a strike needs, the ragdoll weight and daze that disable a body, and the bones read to
/// measure it. The values written here are the fallbacks when a prototype leaves a field out; CombatPostureSystem reads
/// everything from the component.
/// </summary>
public struct CombatPostureConfigComponent : IComponent
{
    /// <summary>The head must be at least this high (m) above the feet's root to strike: lower, the body is sitting, kneeling or lying.</summary>
    public float StrikeMinHeadHeight = 0.95f;
    /// <summary>Most the trunk (hips to chest) may lean off the character's up (degrees) to strike.</summary>
    public float StrikeMaxTrunkTilt = 50f;
    /// <summary>A body this woozy (below 1) or an animated ragdoll with more physics weight than this cannot strike.</summary>
    public float MaxWoozy = 0.25f;
    public float MaxRagdollPhysicsWeight = 0.3f;
    /// <summary>The bones measured for the head height and trunk tilt.</summary>
    public string HeadBone = "head";
    public string HipsBone = "hips";
    public string ChestBone = "chest";

    public CombatPostureConfigComponent() { }
}
