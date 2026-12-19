namespace Asswipe.Shared.Prototypes.Combat;

/// <summary>The limb an attack strikes with.</summary>
public enum AttackLimb : byte
{
    HandR = 0,
    HandL,
    FootR,
    FootL,
    /// <summary>Clinch strikes: the knee (the thigh's end) and the elbow (the upper arm's end).</summary>
    KneeR,
    KneeL,
    ElbowR,
    ElbowL,
}

