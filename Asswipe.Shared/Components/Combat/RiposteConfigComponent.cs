using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Shared.Components.Combat;

/// <summary>The bone of an attacker's limb that a counter at that limb goes for (the forearm of a parried punch).</summary>
public struct RiposteLimbBone
{
    public AttackLimb Limb;
    public string Bone = "";

    public RiposteLimbBone() { }
    public RiposteLimbBone(AttackLimb limb, string bone) { Limb = limb; Bone = bone; }
}

/// <summary>
/// How a fighter answers a stopped blow (authored in the entity prototype, <c>- type: RiposteConfig</c>): how long the
/// riposte stays open after the attacker's weapon is back, and which bone of the attacker a counter at each limb aims at.
/// The values written here are the fallbacks when a prototype leaves a field out; RiposteSystem reads everything from the component.
/// </summary>
public struct RiposteConfigComponent : IComponent
{
    /// <summary>Seconds after the parry's recovery in which the defender can still answer.</summary>
    public float CounterGrace = 0.4f;

    /// <summary>The bone a counter aims at when the attacker's limb has no entry in <see cref="LimbBones"/>.</summary>
    public string FallbackBone = "forearm.R";

    public RiposteLimbBone[] LimbBones =
    {
        new(AttackLimb.HandL, "forearm.L"), new(AttackLimb.HandR, "forearm.R"),
        new(AttackLimb.ElbowL, "upper_arm.L"), new(AttackLimb.ElbowR, "upper_arm.R"),
        new(AttackLimb.FootL, "shin.L"), new(AttackLimb.FootR, "shin.R"),
        new(AttackLimb.KneeL, "thigh.L"), new(AttackLimb.KneeR, "thigh.R"),
    };

    public RiposteConfigComponent() { }
}
