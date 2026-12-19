namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// How a bare-handed blow's weight is worked out (authored in the entity prototype, <c>- type: StrikeImpactConfig</c>): the
/// limb chains whose mass it carries, how much of each the striking point has, the stiffness strength gives it, and the
/// collision it makes with the struck body. The values written here are the fallbacks when a prototype leaves a field out;
/// StrikeImpactSystem reads everything from the component.
/// </summary>
public struct StrikeImpactConfigComponent : IComponent
{
    /// <summary>Contact impulses from the limbs' and bodies' masses (off: the weapon's fixed fist mass).</summary>
    public bool PhysicalStrikes = true;
    /// <summary>Restitution of a blow (flesh on flesh: most of the energy goes into the bodies).</summary>
    public float Restitution = 0.2f;
    /// <summary>Overall scale of the contact impulse (tuning).</summary>
    public float ImpulseScale = 0.8f;
    /// <summary>Slowest closing speed (m/s) the impulse is worked out at, and the floor on the reduced mass's divisor (kg).</summary>
    public float MinSpeed = 0.5f;
    public float MinMassKg = 0.1f;
    /// <summary>The damage scale a blow's effective mass gives is kept between these.</summary>
    public float MinDamageScale = 0.55f;
    public float MaxDamageScale = 1.5f;

    /// <summary>Bones of each limb whose ragdoll bodies the blow's mass is summed from.</summary>
    public string[] ArmChainL = { "upper_arm.L", "forearm.L", "hand.L" };
    public string[] ArmChainR = { "upper_arm.R", "forearm.R", "hand.R" };
    public string[] LegChainL = { "thigh.L", "shin.L", "foot.L" };
    public string[] LegChainR = { "thigh.R", "shin.R", "foot.R" };

    /// <summary>Share of the limb's chain mass the striking point carries, and the move's default share of the body, per striking point.</summary>
    public float HandChainShare = 0.55f, HandBodyShare = 0.04f;
    public float FootChainShare = 0.4f, FootBodyShare = 0.03f;
    public float KneeChainShare = 0.6f, KneeBodyShare = 0.06f;
    public float ElbowChainShare = 0.7f, ElbowBodyShare = 0.05f;

    /// <summary>Body mass (kg) a rig with no ragdoll profile counts as having, and the share of it a leg or an arm has when the profile lacks the chain.</summary>
    public float DefaultBodyMassKg = 75f;
    public float LegFallbackShare = 0.16f;
    public float ArmFallbackShare = 0.05f;
    /// <summary>Stiffness strength and limb condition give the striking mass: base + condition share x limb strength, times sqrt(strength).</summary>
    public float StiffnessBase = 0.45f;
    public float StiffnessCondition = 0.55f;

    /// <summary>Share of the struck body's mass a blow's target is braced by, per zone, and the share of the body a struck bone counts as with no profile entry.</summary>
    public float StruckFallbackShare = 0.05f;
    public float BracedHead = 0.03f;
    public float BracedNeck = 0.05f;
    public float BracedTorso = 0.12f;
    public float BracedUpperLimb = 0.04f;
    public float BracedOther = 0.015f;

    public StrikeImpactConfigComponent() { }
}
