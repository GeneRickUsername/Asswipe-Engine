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
    Staggered,
    /// <summary>A blow and a guard locked together on a rail (both sides), see CombatActionSystem's clash.</summary>
    Bound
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
    /// <summary>Direction held with the attack (move map): forward, back, left or right of the facing, or neutral.</summary>
    public Asswipe.Shared.Prototypes.Combat.MoveDirection Direction;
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
    /// <summary>The guard coming up, 0..1 (at the defender's agility); a block counts only once it is up.</summary>
    [YamlIgnore] public float GuardRaise;
    /// <summary>Move-map input pressed during a move, picked from its links when it can chain.</summary>
    [YamlIgnore] public Asswipe.Shared.Prototypes.Combat.MoveInput QueuedInput;
    [YamlIgnore] public Asswipe.Shared.Prototypes.Combat.MoveDirection QueuedDirection;
    /// <summary>Bound: the other side of the bind, whether this side is the attacker, and the strike weight held.</summary>
    [YamlIgnore] public Entity BindWith;
    [YamlIgnore] public bool BindAttacker;
    [YamlIgnore] public float BindStrike;
    /// <summary>Speed multiplier of the actions (agility), refreshed each frame.</summary>
    [YamlIgnore] public float Speed;

    public CombatActionComponent()
    {
        StaggerTime = 0.7f;
        ChainWindow = 0.3f;
        Intent = default;
        State = CombatActionState.Idle;
        StateTime = 0f; StateLength = 0f; ComboIndex = 0; HeavyAttack = false; ChainQueued = false; ThrowQueued = false;
        Blocking = false; BlockTime = 0f; Ducking = false; SwapTarget = -1; FireCooldown = 0f; DrawAmount = 0f;
        HitThisSwing = null; ChainCount = 0;
        GuardRaise = 0f; QueuedInput = default; QueuedDirection = default;
        BindWith = Entity.Null; BindAttacker = false; BindStrike = 0f; Speed = 1f;
    }

    public readonly bool Staggered => State == CombatActionState.Staggered;
    public readonly bool Busy => State is not (CombatActionState.Idle or CombatActionState.Drawing);
}
