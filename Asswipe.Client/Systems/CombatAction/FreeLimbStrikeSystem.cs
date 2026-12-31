using Arch.Core.Extensions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Which limbs a fighter can use while some are bound or held (<see cref="CombatRules.LimbFree"/>). A move whose limb is taken
/// is cut off, and a press while the weapon can't swing goes to the body's natural weapon for that one move
/// (<see cref="FreeLimbStrikeComponent"/>): a punch, a kick or a knee with whatever is left.
/// </summary>
public sealed class FreeLimbStrikeSystem : EntitySystem
{
    [Dependency] private CombatWeaponrySystem _weaponry = default!;

    public static bool Striking(Entity e) => e.Has<FreeLimbStrikeComponent>() && e.Get<FreeLimbStrikeComponent>().Active;

    /// <summary>Every hand on the weapon in hand is free (true with none in hand).</summary>
    public static bool WeaponFree(Entity e)
    {
        var item = new WeaponView(e).Held;
        if (item == Entity.Null) return true;
        foreach (var hand in HandsSystem.All(e))
            if (HandsSystem.Held(hand) == item && !CombatRules.LimbFree(e, HandLimb(hand))) return false;
        return true;
    }

    public static AttackLimb HandLimb(Entity hand) => hand.Get<HandComponent>().Left ? AttackLimb.HandL : AttackLimb.HandR;

    /// <summary>Whether <paramref name="move"/> of <paramref name="w"/> can be thrown now.</summary>
    public static bool CanUse(Entity e, CombatWeaponPrototype w, AttackDefinition move)
    {
        var limb = CombatRules.PhysicalLimb(e, move.Limb);
        bool hand = limb is AttackLimb.HandL or AttackLimb.HandR;
        if (hand && w.Kind != WeaponKind.Unarmed) return WeaponFree(e);
        if (!CombatRules.LimbFree(e, limb)) return false;
        // Beside a taken weapon, a fist is a hand with nothing in it.
        if (!hand || !Striking(e)) return true;
        foreach (var h in HandsSystem.All(e))
            if (HandsSystem.Valid(h) && HandLimb(h) == limb) return HandsSystem.Held(h) == Entity.Null;
        return true;
    }

    /// <summary>The move that is out uses a limb that has been taken.</summary>
    public bool CutOff(Entity e, in CombatActionComponent a)
    {
        if (a.State is CombatActionState.Drawing or CombatActionState.Throwing or CombatActionState.Reloading or CombatActionState.Swapping) return !WeaponFree(e);
        if (a.State is not (CombatActionState.Windup or CombatActionState.Active)) return false;
        var w = _weaponry.CurrentWeapon(e);
        // A pull is done with the hand that holds.
        return CombatRules.CurrentAttack(w, a) is { Kind: not MoveKind.Trip } move && !CanUse(e, w!, move);
    }

    /// <summary>Between moves: takes the weapon's actions off the intent while it is taken, and sends an attack to a free limb.</summary>
    public void Restrict(Entity e, in CombatActionComponent a, ref CombatActionIntent intent)
    {
        bool has = e.Has<FreeLimbStrikeComponent>();
        if (has && a.State == CombatActionState.Idle) e.Get<FreeLimbStrikeComponent>().Active = false;
        if (WeaponFree(e)) return;
        intent.Throw = intent.Reload = intent.Block = false;
        intent.SwapTo = null;
        intent.SwapStep = 0;
        if (a.State != CombatActionState.Idle) return;
        intent.AttackHeld = false;
        if (has && (intent.Attack || intent.Heavy)) e.Get<FreeLimbStrikeComponent>().Active = true;
    }
}
