namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// How a fighter staggers when a blow is defended or lands on hard armor (authored in the entity prototype,
/// <c>- type: StaggerConfig</c>): the limb that recoils, how high its recoil point sits (m), the least recoil impulse and
/// the stagger scales for a parry, a guard break and armor recoil. The values written here are the fallbacks when a
/// prototype leaves a field out; CombatReactionSystem reads everything from the component.
/// </summary>
public struct StaggerConfigComponent : IComponent
{
    /// <summary>Bone whose recoil reaction is played when the weapon arm is knocked back.</summary>
    public string RecoilBone = "forearm.R";
    /// <summary>Height (m) above the feet the recoil reaction is applied.</summary>
    public float RecoilHeight = 1.2f;
    /// <summary>Least recoil impulse applied (N*s).</summary>
    public float MinRecoilImpulse = 12f;
    /// <summary>Stagger scales for a parry, a guard break and a blade bouncing off hard armor.</summary>
    public float ParryScale = 1f, GuardBreakScale = 1f, ArmorRecoilScale = 0.5f;

    public StaggerConfigComponent() { }
}
