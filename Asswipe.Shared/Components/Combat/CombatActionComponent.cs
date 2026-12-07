using YamlDotNet.Serialization;

namespace Asswipe.Shared.Components.Combat;

public enum CombatActionState : byte
{
    Idle = 0,
    Windup,
    Active,
    Recovery,
    Throwing,
    Swapping,
    Reloading,
    Drawing,
    Staggered
}

/// <summary>What a controller asks of the combat layer this frame (edge fields are consumed).</summary>
public struct CombatActionIntent
{
    public bool Attack;
    public bool Heavy;
    /// <summary>Held: draw a bow / hold the trigger.</summary>
    public bool AttackHeld;
    public bool Throw;
    public bool Block;
    public bool Duck;
    public bool Reload;
    /// <summary>Slot to swap to (-1 = unarmed); null = no swap.</summary>
    public int? SwapTo;
    /// <summary>+1 / -1: cycle slots.</summary>
    public int SwapStep;
}

/// <summary>
/// Attack, throw, swap and guard state (<c>- type: CombatAction</c>), shared by the player and enemies.
/// CombatActionSystem runs it; DamageSystem reads the guard, duck and stagger when this character is hit.
/// </summary>
public struct CombatActionComponent : IComponent
{
    /// <summary>Seconds of stagger after a parry or a guard break.</summary>
    public float StaggerTime;
    /// <summary>Seconds after an attack's recovery starts in which the next combo input chains.</summary>
    public float ChainWindow;

    [YamlIgnore] public CombatActionIntent Intent;
    [YamlIgnore] public CombatActionState State;
    [YamlIgnore] public float StateTime;
    [YamlIgnore] public float StateLength;
    [YamlIgnore] public int ComboIndex;
    [YamlIgnore] public bool HeavyAttack;
    [YamlIgnore] public bool ChainQueued;
    [YamlIgnore] public bool ThrowQueued;
    [YamlIgnore] public bool Blocking;
    [YamlIgnore] public float BlockTime;
    [YamlIgnore] public bool Ducking;
    [YamlIgnore] public int SwapTarget;
    [YamlIgnore] public float FireCooldown;
    [YamlIgnore] public float DrawAmount;
    /// <summary>Entities already hit by the current swing (one hit per target per swing).</summary>
    [YamlIgnore] public List<Entity>? HitThisSwing;
    /// <summary>Combo/chain counter for the last finished chain (UI, tests).</summary>
    [YamlIgnore] public int ChainCount;

    public CombatActionComponent()
    {
        StaggerTime = 0.7f;
        ChainWindow = 0.3f;
        Intent = default;
        State = CombatActionState.Idle;
        StateTime = 0f; StateLength = 0f; ComboIndex = 0; HeavyAttack = false; ChainQueued = false; ThrowQueued = false;
        Blocking = false; BlockTime = 0f; Ducking = false; SwapTarget = -1; FireCooldown = 0f; DrawAmount = 0f;
        HitThisSwing = null; ChainCount = 0;
    }

    public readonly bool Staggered => State == CombatActionState.Staggered;
    public readonly bool Busy => State is not (CombatActionState.Idle or CombatActionState.Drawing);
}
