namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Parries, clashes and blade contact (authored in the entity prototype, <c>- type: ParryConfig</c>): the minimum guard
/// raise that meets a blow, the shin hold scale, the parry's restitution, kick scale, peak displacement, defender share and
/// glance, the clash damage scale, the blade contact slack, and the bone names read during the exchange. The values
/// written here are the fallbacks when a prototype leaves a field out; ParrySystem and BladeContactSystem read them from
/// the component.
/// </summary>
public struct ParryConfigComponent : IComponent
{
    /// <summary>How far up (0..1) a blocking forearm or shin must be to take a blow that meets it on its way.</summary>
    public float BlockMeetRaise = 0.1f;
    /// <summary>How much more a shin holds than a forearm.</summary>
    public float ShinHoldScale = 1.5f;
    /// <summary>Restitution of a parry (low: a knock, not a bounce), the size of its kick, and the most the attacker's tip is displaced (m).</summary>
    public float ParryRestitution = 0.2f, ParryKickScale = 1.5f, ParryMaxPeak = 0.4f;
    /// <summary>Share of the parry's push the guarding weapon takes (its own recoil).</summary>
    public float ParryDefenderShare = 0.4f;
    /// <summary>Overall scale of the damage a clash does to the flesh of either side (tuning).</summary>
    public float ClashDamageScale = 0.35f;
    /// <summary>Share of a parried blow that still reaches a forearm that parried bare.</summary>
    public float ParryGlance = 0.35f;
    /// <summary>Extra reach (m) around a guarding weapon's blade within which a sweep counts as having met it.</summary>
    public float BladeContactSlack = 0.03f;
    /// <summary>The throwing arm bones checked for the nearest guard, and the core bones the raised forearms also cover.</summary>
    public string[] GuardArmBones = { "forearm.L", "forearm.R" };
    public string[] BehindGuardBones = { "head", "neck", "chest" };
    /// <summary>Hand and arm bone names used when naming the guarding and attacking limbs.</summary>
    public string LeftHandBone = "hand.L", RightHandBone = "hand.R", LeftArmBone = "forearm.L", RightArmBone = "forearm.R";
    /// <summary>Least closing speed (m/s), extra defender mass (kg) for a weapon guard and the body share counted as flesh.</summary>
    public float MinClosingSpeed = 0.5f, WeaponGuardExtraMass = 1.5f, FleshMassShare = 0.04f, MinFleshMass = 1.5f;
    /// <summary>Least flesh damage a clash must deal to apply it (HP), and the share of the parry momentum pushed into the defender's balance.</summary>
    public float MinFleshDamage = 0.01f, BalancePushShare = 0.12f, MinBalanceMass = 20f;
    /// <summary>Blade-crossing timing floor and the minimum fractional recovery after a blocked blow (s).</summary>
    public float BladeCrossTiming = 0.8f, MinBlockedRecovery = 0.3f, MinRecoveredEdgeTime = 0.1f;
    /// <summary>Fallback spring profile of a bare-handed guard (frequency Hz, damping, response).</summary>
    public float FallbackSpringF = 6f, FallbackSpringZeta = 0.7f, FallbackSpringResponse = 0f;
    /// <summary>Placement quality on the guard's limb/weapon and off it, and the least guard power divisor.</summary>
    public float PlacementOnLimb = 1f, PlacementOff = 0.8f, MinGuardPower = 0.01f;
    /// <summary>Offset (m) off the guard's centre still counted as on the guarding side, and the least melee blade length (m) that is solid.</summary>
    public float SideDeadzone = 0.05f, MinBladeContactLength = 0.05f;

    public ParryConfigComponent() { }
}
