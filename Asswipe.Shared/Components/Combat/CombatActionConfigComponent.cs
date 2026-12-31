namespace Asswipe.Shared.Components.Combat;

/// <summary>
/// Orchestration fallbacks for a fighter's action state (authored in the entity prototype, <c>- type: CombatActionConfig</c>):
/// the block lockout while the weapon is off its line, the speed floor, the default active/recovery windows and the guard
/// lowering rate. The values written here are the fallbacks when a prototype leaves a field out; CombatActionSystem reads
/// everything from the component.
/// </summary>
public struct CombatActionConfigComponent : IComponent
{
    /// <summary>Seconds a fighter can't press another blow while its weapon is off its line.</summary>
    public float OffLineLockout = 0.05f;
    /// <summary>Least speed scale a fighter acts at.</summary>
    public float MinSpeedScale = 0.05f;
    /// <summary>Active and recovery lengths used when a move has no timing data (s).</summary>
    public float DefaultActiveTime = 0.1f, DefaultRecoveryTime = 0.2f;
    /// <summary>How much slower the guard comes down than up (multiplier on the raise time).</summary>
    public float GuardLowerScale = 1.5f;
    /// <summary>Auto-defence weight at which the guard counts as fully up.</summary>
    public float AutoDefendFullWeight = 0.85f;

    public CombatActionConfigComponent() { }
}
