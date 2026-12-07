using System.Numerics;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Prototypes.Physics;

namespace Asswipe.Shared.Combat;

/// <summary>The defender's side of a hit.</summary>
public struct DefenderState
{
    public bool Evading;
    public bool Ducking;
    public bool Blocking;
    /// <summary>Seconds the guard has been up.</summary>
    public float BlockTime;
    /// <summary>Unit facing on the ground plane.</summary>
    public Vector3 Facing;
    /// <summary>Guard: the shield in the offhand, else the weapon in hand (fists guard too, badly).</summary>
    public CombatWeaponPrototype? Guard;
}

/// <summary>
/// Pure defense rules shared by players and enemies. Order: evasion frames, ducking under high attacks, then the guard
/// (parry window, guard break, block). Bullets are only stopped by a shield; melee and thrown weapons by any guard in
/// its arc. What a block lets through is resolved by DamageSystem through the shield's layers and the armor.
/// </summary>
public static class DefenseRules
{
    public static DefenseOutcome Resolve(in DefenderState defender, in DamageInput input, HitZone zone)
    {
        bool bullet = input.Type == DamageType.Ballistic;

        if (defender.Evading && !bullet) return DefenseOutcome.Evaded;

        if (defender.Ducking && (input.Height == AttackHeight.High || (!input.IsMelee && zone is HitZone.Head or HitZone.Neck)))
            return DefenseOutcome.Ducked;

        var guard = defender.Guard;
        if (!defender.Blocking || guard == null) return DefenseOutcome.None;

        bool shield = guard.Kind == WeaponKind.Shield || guard.ShieldLayers.Count > 0;
        if (!input.IsMelee && !shield && input.Type != DamageType.Throwable) return DefenseOutcome.None; // can't sword-block a bullet or arrow

        // In the guard arc: the attack comes from in front.
        Vector3 from = -input.Direction;
        from.Y = 0f;
        Vector3 facing = defender.Facing;
        facing.Y = 0f;
        if (from.LengthSquared() > 1e-6f && facing.LengthSquared() > 1e-6f)
        {
            float cos = Vector3.Dot(Vector3.Normalize(from), Vector3.Normalize(facing));
            if (cos < MathF.Cos(guard.GuardArcDegrees * 0.5f * MathF.PI / 180f)) return DefenseOutcome.None;
        }

        if (defender.BlockTime <= guard.ParryWindow && !bullet) return DefenseOutcome.Parried;
        if (input.Momentum > guard.GuardStrength) return DefenseOutcome.GuardBroken;
        return DefenseOutcome.Blocked;
    }
}
