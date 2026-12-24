using Asswipe.Shared.Prototypes.Combat;
namespace Asswipe.Shared.Components.Combat;

/// <summary>What a controller asks of the combat layer this frame (edge fields are consumed).</summary>
public struct CombatActionIntent
{
    public bool Attack;
    public bool Heavy;
    /// <summary>With <see cref="Attack"/>: the press comes from a button that has to stay down (<see cref="AttackHeld"/>) for the strike
    /// to go through; let go early, it is a feint (FeintSystem).</summary>
    public bool HoldToStrike;
    /// <summary>Held: keep striking / draw a bow / hold the trigger.</summary>
    public bool AttackHeld;
    public bool Throw;
    public bool Block;
    public bool Duck;
    public bool Reload;
    /// <summary>Take hold of the opponent with a free hand, or let go; with <see cref="Direction"/> back, break free (ClinchSystem).</summary>
    public bool Grab;
    /// <summary>Slot to swap to (-1 = unarmed); null = no swap.</summary>
    public int? SwapTo;
    /// <summary>+1 / -1: cycle slots.</summary>
    public int SwapStep;
    /// <summary>Direction held with the attack (move map): forward, back, left or right of the facing, or neutral.</summary>
    public MoveDirection Direction;
    /// <summary>Where on the opponent a press wants to land (pose graph): high (the head), middle (the trunk) or low (the
    /// groin and legs). A strike of that band is drawn from the pool, else one a band away, then two (TargetBands).
    /// Null (the default): picked on the strike by the opponent's vital spot nearest one of the high, middle and low points
    /// (CombatActionSystem.ClosestVital).</summary>
    public AttackHeight? TargetHeight;
}

