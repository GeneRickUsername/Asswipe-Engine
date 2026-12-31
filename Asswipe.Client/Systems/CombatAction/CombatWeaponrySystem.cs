using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Skills;
using Asswipe.Shared.Components.Weapons;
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
    [Dependency] private Asswipe.Shared.Systems.Weapons.FirearmSystem _firearms = default!;
    [Dependency] private DamageSystem _damage = default!;
    [Dependency] private ThrowSystem _throws = default!;

    public static CombatWeaponryConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<CombatWeaponryConfigComponent>() ? e.Get<CombatWeaponryConfigComponent>() : new CombatWeaponryConfigComponent();

    public CombatWeaponPrototype? ForGrip(Entity e, string id) => Proto.TryIndex<CombatWeaponPrototype>(id);

    public CombatWeaponPrototype? CurrentWeapon(Entity e)
    {
        var held = new WeaponView(e).Held;
        if (held != Entity.Null && !FreeLimbStrikeSystem.Striking(e)) return ForGrip(e, held.Get<WeaponItemComponent>().Weapon);
        var un = NaturalWeaponsComponent.UnarmedOf(e);
        return un.IsValid ? Proto.TryIndex<CombatWeaponPrototype>(un.Id!) : null;
    }

    /// <summary>The weapon in the active hand, whatever the fighter strikes with, or null.</summary>
    public CombatWeaponPrototype? HeldWeapon(Entity e) =>
        new WeaponView(e).Held is var held && held != Entity.Null ? ForGrip(e, held.Get<WeaponItemComponent>().Weapon) : null;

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
        // Unfamiliar specialized combat style penalty (Nameless base stance is always 0 cost!).
        if (e.Has<CombatStyleComponent>() && (mw == null || !mw.IsRanged))
        {
            ref readonly var style = ref e.Get<CombatStyleComponent>();
            bool armed = mw != null && mw.Kind != WeaponKind.Unarmed;
            string styleId = armed
                ? CombatStyleCatalog.DerivationOf(style.SwordStyle).MovesetId
                : CombatStyleCatalog.DerivationOf(style.UnarmedStyle).MovesetId;
            bool proficient = e.Has<ProficienciesComponent>() && e.Get<ProficienciesComponent>().IsProficient(styleId);
            if (!proficient)
            {
                var cost = style.CurrentCost(armed);
                ev.AttackRoll += cost.AttackRollPenalty;
                ev.DefenseRoll += cost.DefenseRollPenalty;
            }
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
    [Dependency] private Asswipe.Client.Systems.Hands.HandsSystem _hands = default!;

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

        Entity thrownItem = Entity.Null;
        // Detach the actual held weapon entity instead of destroying it so it flies visibly and can be picked up again.
        if (l.Current >= 0 && l.Current < l.Count && l.ItemAt(l.Current) != null)
        {
            l.SetAmmo(l.Current, l.AmmoAt(l.Current) - 1);
            if (l.AmmoAt(l.Current) <= 0)
            {
                Entity held = l.Held;
                if (SkeletonHierarchy.IsAlive(held) && _hands.LetGo(e, held))
                    thrownItem = held;
                else
                    _grips.Consume(e, held);
            }
        }

        _throws.Launch(e, w, chained, thrownItem);
    }

    public void FireRanged(Entity e, ref CombatActionComponent a, in WeaponView l, CombatWeaponPrototype w, float speedScale)
    {
        var ammo = w.Ammo.IsValid ? Proto.TryIndex<AmmoPrototype>(w.Ammo.Id!) : null;
        if (ammo == null || l.Current < 0 || l.AmmoAt(l.Current) <= 0) return;
        if (w.Kind == WeaponKind.Firearm)
        {
            if (!_firearms.TryMuzzle(e, out var muzzle))
            {
                // Fallback for distant/LOD AI shooters whose held weapon socket was deferred this frame:
                // fire cleanly from AimComponent's aimed muzzle origin and direction toward their target.
                if (e.Has<Asswipe.Shared.Components.Player.AimComponent>() && e.Has<TransformComponent>())
                {
                    ref readonly var aim = ref e.Get<Asswipe.Shared.Components.Player.AimComponent>();
                    if (aim.Aiming && aim.GunDirection.LengthSquared() > 0.25f)
                        muzzle = new Asswipe.Shared.Weapons.MuzzleRay(aim.GunOrigin, Vector3.Normalize(aim.GunDirection));
                    else if (aim.Aiming && aim.Direction.LengthSquared() > 0.25f)
                    {
                        var dir = Vector3.Normalize(aim.Direction);
                        muzzle = new Asswipe.Shared.Weapons.MuzzleRay(aim.Origin + (dir * 0.65f).ToDouble(), dir);
                    }
                }
                if (!muzzle.Valid) return;
            }
            int remaining = l.AmmoAt(l.Current) - 1;
            l.SetAmmo(l.Current, remaining);
            a.FireCooldown = w.FireInterval;
            _firearms.EmitShot(e, muzzle, w.Ammo.Id!, w.MagazineSize - remaining);
            return;
        }
        l.SetAmmo(l.Current, l.AmmoAt(l.Current) - 1);
        a.FireCooldown = w.FireInterval;
        var cfg = Config(e);
        var t = e.Get<TransformComponent>();
        Vector3 facing = CombatRules.Facing(t), up = CombatRules.Up(t);
        var origin = t.Position + (up * cfg.MuzzleHeight + facing * cfg.MuzzleForward).ToDouble();
        _damage.Fire(origin, facing, ammo.ToInput(ammo.MuzzleVelocityMps * speedScale), e, cfg.FireRange);
    }
}
