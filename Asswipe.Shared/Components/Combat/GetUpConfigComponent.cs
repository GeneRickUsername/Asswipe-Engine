namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// How a knocked-down body gets back up (authored in the entity prototype, <c>- type: GetUpConfig</c>): the resting tone while
/// down, the quick get-up, the struggle of a body too weak to stand and the self-righting before a get-up. The values written
/// here are the fallbacks when a prototype leaves a field out; GetUpSystem reads everything from the component.
/// </summary>
public struct GetUpConfigComponent : IComponent
{
    /// <summary>The blend back to animation for a normal get-up (s), also the default of GetUp's argument.</summary>
    public const float DefaultRecoverySeconds = 0.35f;

    /// <summary>Legs x motor gain a body needs to try getting up (above BalanceSystem's collapse line, with a margin).</summary>
    public float GetUpMinStrength = 0.28f;
    /// <summary>The struggle of a body too weak to get up is on.</summary>
    public bool Struggle = true;
    /// <summary>The least strength that still tries to get up (below it, it lies still).</summary>
    public float StruggleMinStrength = 0.04f;
    /// <summary>How long each try lasts (s).</summary>
    public float StruggleSeconds = 1.6f;
    /// <summary>The rest between tries (s), at random in this range ...</summary>
    public float StruggleRestMin = 1.2f;
    /// <summary>... up to this.</summary>
    public float StruggleRestMax = 3f;
    /// <summary>Self-righting before a get-up is on.</summary>
    public bool SelfRighting = true;
    /// <summary>How long self-righting takes (s).</summary>
    public float RightingSeconds = 0.45f;
    /// <summary>The muscle it rights itself with.</summary>
    public float RightingMuscle = 0.8f;
    /// <summary>The roll's spin (rad/s).</summary>
    public float RightingRollSpeed = 5f;
    /// <summary>The push-off (m/s2 at full muscle).</summary>
    public float PushOffAcceleration = 7f;
    /// <summary>How high (m) the push-off lifts the chest off where it lay.</summary>
    public float RightingLift = 0.25f;
    /// <summary>The share of face-up bodies that roll onto their front first.</summary>
    public float RollOverChance = 0.5f;
    /// <summary>Blend into the get-up after self-righting (s; shorter: the body is already in the get-up's pose).</summary>
    public float RightedRecoverySeconds = 0.35f;
    /// <summary>Root body speed (m/s) under which a quick get-up is allowed.</summary>
    public float QuickGetUpMaxSpeed = 6.5f;
    /// <summary>Knocked down in water, it starts to swim after this long (s), once it is slower than this (m/s) and no floor is this near under it (m).</summary>
    public float SwimDelay = 0.6f, SwimMaxSpeed = 2.5f, SwimOverFloor = 2.5f;
    /// <summary>Legs x motor gain needed for the quick get-up; weaker, it waits for the slow one.</summary>
    public float QuickGetUpMinStrength = 0.45f;
    /// <summary>Blend back to animation for a quick get-up (s).</summary>
    public float QuickRecoverySeconds = 0.20f;
    /// <summary>Blend from a ragdoll gone limp on purpose into the crouch (s).</summary>
    public float LimpRecoverySeconds = 0.28f;
    /// <summary>The share of that blend it stays down in the crouch for, before it may stand.</summary>
    public float LimpCrouchShare = 0.8f;
    /// <summary>Muscle a downed body relaxes to while it lies there and nothing else asks for more.</summary>
    public float DownRestingMuscle = 0.22f;
    /// <summary>Blend back to animation for a normal get-up (s).</summary>
    public float RecoverySeconds = DefaultRecoverySeconds;

    public GetUpConfigComponent() { }
}
