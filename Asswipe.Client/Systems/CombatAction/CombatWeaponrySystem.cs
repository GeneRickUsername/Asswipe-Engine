using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Prototypes.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// What a fighter holds and how it handles it: the current weapon and its modifiers, the attack roll,
/// swapping, the guard weapon, starting and releasing throws, and firing ranged weapons. Tuned by the fighter's
/// <see cref="CombatWeaponryConfigComponent"/>.
/// </summary>
public sealed class CombatWeaponrySystem : EntitySystem
{
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private ThrowSystem _throws = default!;

    public static CombatWeaponryConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<CombatWeaponryConfigComponent>() ? e.Get<CombatWeaponryConfigComponent>() : new CombatWeaponryConfigComponent();

    public CombatWeaponPrototype? CurrentWeapon(Entity e)
    {
        var held = new WeaponView(e).Held;
        if (held != Entity.Null && !FreeLimbStrikeSystem.Striking(e)) return Proto.TryIndex<CombatWeaponPrototype>(held.Get<WeaponItemComponent>().Weapon);
        var un = NaturalWeaponsComponent.UnarmedOf(e);
        return un.IsValid ? Proto.TryIndex<CombatWeaponPrototype>(un.Id!) : null;
    }

    /// <summary>The weapon in the active hand, whatever the fighter strikes with, or null.</summary>
    public CombatWeaponPrototype? HeldWeapon(Entity e) =>
        new WeaponView(e).Held is var held && held != Entity.Null ? Proto.TryIndex<CombatWeaponPrototype>(held.Get<WeaponItemComponent>().Weapon) : null;

    /// <summary>The fighter's flat attack roll, defense roll and speed modifiers: what the subscribers of <see cref="CombatModifierEvent"/> make of them.</summary>
    public CombatModifierEvent ModifiersOf(Entity e)
    {
        var ev = new CombatModifierEvent(e);
        RaiseLocalEvent(ref ev);
        // The moveset's flat penalty, until the fighter is proficient in it.
        var mw = CurrentWeapon(e);
        if (mw is { MovesetPenalty: not 0 } w
            && !(e.Has<ProficienciesComponent>() && e.Get<ProficienciesComponent>().IsProficient(w.MovesetId)))
        {
            ev.AttackRoll += w.MovesetPenalty; ev.DefenseRoll += w.MovesetPenalty; ev.Speed += w.MovesetPenalty;
        }
        return ev;
    }

    /// <summary>Rolls an attack against a defense, asking both fighters for their flat bonuses and their dice first.</summary>
    public CombatRollResult RollAttack(ref SharedRandom random, Entity attacker, Entity defender) =>
        CombatRoll.Resolve(ref random,
            RollRules.For(attacker, defender, RollKind.Attack, ModifiersOf(attacker).AttackRoll),
            RollRules.For(defender, attacker, RollKind.Defense, ModifiersOf(defender).DefenseRoll),
            RollRules.For(attacker, defender, RollKind.Fumble),
            RollRules.For(defender, attacker, RollKind.Fumble));

    [Dependency] private WeaponGripSystem _grips = default!;

    public CombatWeaponPrototype? DefenderGuard(Entity e)
    {
        var held = new WeaponView(e).Held;
        var inHand = held == Entity.Null ? null : Proto.TryIndex<CombatWeaponPrototype>(held.Get<WeaponItemComponent>().Weapon);
        CombatWeaponPrototype? guard = null;
        var off = NaturalWeaponsComponent.OffhandOf(e);
        if (off.IsValid && !(inHand?.TwoHanded ?? false)) guard = Proto.TryIndex<CombatWeaponPrototype>(off.Id!);
        guard ??= inHand;
        var un = NaturalWeaponsComponent.UnarmedOf(e);
        if (guard == null && un.IsValid) guard = Proto.TryIndex<CombatWeaponPrototype>(un.Id!);
        return guard;
    }

    /// <summary>Seconds a bow takes to draw fully (the weapon's draw time or the configured fallback).</summary>
    public float DrawSeconds(Entity e, CombatWeaponPrototype? w)
    {
        var cfg = Config(e);
        return MathF.Max(cfg.MinDrawSeconds, w?.DrawSeconds ?? cfg.DefaultDrawSeconds);
    }

    /// <summary>Shot speed scale after a partial bow draw.</summary>
    public float DrawSpeedScale(Entity e, float drawAmount)
    {
        var cfg = Config(e);
        return cfg.PartialDrawSpeed + cfg.DrawSpeedSpan * drawAmount;
    }

    public void StartThrow(Entity e, ref CombatActionComponent a, bool chained)
    {
        a.ChainQueued = a.ThrowQueued = false;
        a.HeavyAttack = chained; // reused as "chained" for the release speed bonus
        var tc = ThrowSystem.Config(e);
        CombatRules.Enter(ref a, CombatActionState.Throwing, chained ? tc.ChainedWindup : tc.Windup);
    }

    public void StartSwap(Entity e, ref CombatActionComponent a, in WeaponView l, in CombatActionIntent intent)
    {
        int target = intent.SwapTo ?? NextSlot(l, l.Current, intent.SwapStep);
        if (target >= l.Count) return;
        if (target == l.Current) return;
        a.SwapFromItem = l.Held;
        a.SwapToItem = l.ItemAt(target) ?? Entity.Null;
        a.SwapTarget = target;
        a.DrawAmount = 0f;
        // A direct swap puts away one item and draws the other.
        float seconds = HandlingTime(e, a.SwapFromItem) + HandlingTime(e, a.SwapToItem);
        CombatRules.Enter(ref a, CombatActionState.Swapping, seconds);
    }

    private float HandlingTime(Entity owner, Entity item)
    {
        if (item == Entity.Null) return 0f;
        var weapon = Proto.TryIndex<CombatWeaponPrototype>(item.Get<WeaponItemComponent>().Weapon);
        return WieldSystem.HandlingSeconds(item, weapon, Config(owner).DefaultSwapDrawTime);
    }

    public static int NextSlot(in WeaponView l, int from, int step)
    {
        int n = l.Count;
        if (n == 0) return -1;
        int dir = step < 0 ? -1 : 1;
        int pos = from + 1; // cycle positions: 0 = unarmed, 1..n = slots
        for (int k = 1; k <= n + 1; k++)
        {
            int i = ((pos + dir * k) % (n + 1) + (n + 1)) % (n + 1) - 1;
            if (i < 0 || !l.ThrownAt(i)) return i;
        }
        return -1;
    }

    public void Release(Entity e, ref CombatActionComponent a, in WeaponView l)
    {
        var w = CurrentWeapon(e);
        bool chained = a.HeavyAttack;
        CombatRules.EndChain(ref a);
        if (w == null) return;

        _throws.Launch(e, w, chained);

        // The hand is now empty (or one knife fewer).
        if (l.Current >= 0 && l.Current < l.Count && l.ItemAt(l.Current) != null)
        {
            l.SetAmmo(l.Current, l.AmmoAt(l.Current) - 1);
            if (l.AmmoAt(l.Current) <= 0)
            {
                _grips.Consume(e, l.Held);
            }
        }
    }

    public void FireRanged(Entity e, ref CombatActionComponent a, in WeaponView l, CombatWeaponPrototype w, float speedScale)
    {
        var ammo = w.Ammo.IsValid ? Proto.TryIndex<AmmoPrototype>(w.Ammo.Id!) : null;
        if (ammo == null || l.Current < 0 || l.AmmoAt(l.Current) <= 0) return;
        l.SetAmmo(l.Current, l.AmmoAt(l.Current) - 1);
        a.FireCooldown = w.FireInterval;
        var cfg = Config(e);
        var t = e.Get<TransformComponent>();
        Vector3 facing = CombatRules.Facing(t), up = CombatRules.Up(t);
        var origin = t.Position + (up * cfg.MuzzleHeight + facing * cfg.MuzzleForward).ToDouble();
        _damage.Fire(origin, facing, ammo.ToInput(ammo.MuzzleVelocityMps * speedScale), e, cfg.FireRange);
    }
}
