namespace Asswipe.Shared.EntityEffects.Effects;

/// <summary>HackMaster-style fumble effect: drops the entity's active held weapon onto the floor.</summary>
public sealed class DropWeapon : EntityEffect<DropWeapon>
{
    /// <summary>Outward toss speed (m/s) when the weapon slips from the hand.</summary>
    public float TossSpeed { get; set; } = 1.5f;
}

/// <summary>HackMaster-style fumble effect: sprains or pulls a muscle in a limb, causing pain and temporary limb weakness.</summary>
public sealed class SprainLimb : EntityEffect<SprainLimb>
{
    /// <summary>Which limb group to sprain: "Arm", "Leg", or "Random".</summary>
    public string Part { get; set; } = "Arm";
    /// <summary>Immediate pain burst added to NerveComponent.</summary>
    public float Pain { get; set; } = 22f;
    /// <summary>Fractional strength/function damage applied to the sprained limb (0..1).</summary>
    public float Severity { get; set; } = 0.28f;
}

/// <summary>HackMaster-style fumble effect: throws the fumbler off-balance into a stagger or active stumble.</summary>
public sealed class SelfStumble : EntityEffect<SelfStumble>
{
    /// <summary>Horizontal balance push speed (m/s) along the fumbler's own momentum.</summary>
    public float Push { get; set; } = 2.6f;
    /// <summary>Optional leg hobble duration (s) mimicking a twisted ankle or slip.</summary>
    public float HobbleSeconds { get; set; } = 0.35f;
}

/// <summary>HackMaster-style fumble effect: completely drops guard and opens the fighter to a riposte.</summary>
public sealed class LoseGuard : EntityEffect<LoseGuard>
{
    /// <summary>Seconds of guard lockout / vulnerability.</summary>
    public float LockoutSeconds { get; set; } = 0.6f;
}

/// <summary>HackMaster-style fumble effect: strikes or bruises oneself with own momentum or weapon.</summary>
public sealed class SelfHit : EntityEffect<SelfHit>
{
    /// <summary>Pain burst from self-inflicted bruise or graze.</summary>
    public float Pain { get; set; } = 35f;
    /// <summary>Balance push from recoil (m/s).</summary>
    public float Push { get; set; } = 1.8f;
    /// <summary>Whether the self-hit also sprains the striking arm.</summary>
    public float LimbSeverity { get; set; } = 0.2f;
}
