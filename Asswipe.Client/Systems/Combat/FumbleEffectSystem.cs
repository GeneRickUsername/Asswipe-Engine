using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Body;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Data.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.EntityEffects;
using Asswipe.Shared.EntityEffects.Effects;
using Asswipe.Shared.Events.Combat;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Executes HackMaster-inspired fumble <see cref="EntityEffect"/>s raised by <see cref="PoseGraphSystem"/>'s fumble tables:
/// dropping weapons, spraining/pulling limbs, self-stumbles, losing guard, and self-inflicted hits.
/// </summary>
public sealed class FumbleEffectSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private BalanceSystem _balance = default!;
    private SharedRandom _random = new(0x5F3759DFu);

    [Event]
    public void OnDropWeapon(Entity<HandsComponent> ent, ref EntityEffectEvent<DropWeapon> ev)
    {
        Entity item = new WeaponView(ent.Owner).Held;
        if (item == Entity.Null || !SkeletonHierarchy.IsAlive(item)) return;
        if (!_hands.LetGo(ent.Owner, item)) return;
        if (!item.Has<FloorItemComponent>()) AddComponent(item, new FloorItemComponent());
        if (item.Has<TransformComponent>() && ent.Owner.Has<TransformComponent>())
        {
            var t = ent.Owner.Get<TransformComponent>();
            Vector3 away = CombatRules.Facing(t) * 0.45f + Vector3.Cross(CombatRules.Up(t), CombatRules.Facing(t)) * 0.25f;
            item.Get<TransformComponent>().Position += (away * MathF.Max(0.2f, ev.Effect.TossSpeed * 0.25f)).ToDouble();
            if (!item.Has<TransformDirtyComponent>()) AddComponent(item, new TransformDirtyComponent());
        }
    }

    [Event]
    public void OnSprainLimb(Entity<LimbConditionComponent> ent, ref EntityEffectEvent<SprainLimb> ev)
    {
        Limb limb = PickLimb(ent.Owner, ev.Effect.Part);
        float dmg = Math.Clamp(ev.Effect.Severity, 0.05f, 0.85f) * MathF.Max(10f, ent.Comp.MaxDamage);
        ent.Comp.Hurt(limb, dmg);
        AddPain(ent.Owner, ev.Effect.Pain);
    }

    [Event]
    public void OnSelfStumble(Entity<TransformComponent> ent, ref EntityEffectEvent<SelfStumble> ev)
    {
        Vector3 dir = CombatRules.Facing(ent.Comp);
        if (dir.LengthSquared() < 1e-4f) dir = Vector3.UnitZ;
        if (ev.Effect.Push > 0f) _balance.Push(ent.Owner, Vector3.Normalize(dir) * ev.Effect.Push);
        if (ev.Effect.HobbleSeconds > 0f) _balance.Hobble(ent.Owner, ev.Effect.HobbleSeconds);
    }

    [Event]
    public void OnLoseGuard(Entity<CombatActionComponent> ent, ref EntityEffectEvent<LoseGuard> ev)
    {
        ref var a = ref ent.Comp;
        a.GuardRaise = 0f;
        a.Blocking = false;
        a.BlockedLockout = MathF.Max(a.BlockedLockout, ev.Effect.LockoutSeconds);
        var og = new OutOfGuardEvent(OutOfGuardCause.MissedGrab, a.StrikeDefender);
        EventBus.Raise(ent.Owner, ref og);
    }

    [Event]
    public void OnSelfHit(Entity<TransformComponent> ent, ref EntityEffectEvent<SelfHit> ev)
    {
        AddPain(ent.Owner, ev.Effect.Pain);
        if (ent.Owner.Has<LimbConditionComponent>() && ev.Effect.LimbSeverity > 0f)
        {
            ref var lc = ref ent.Owner.Get<LimbConditionComponent>();
            lc.Hurt(PickLimb(ent.Owner, "Arm"), Math.Clamp(ev.Effect.LimbSeverity, 0.05f, 0.7f) * MathF.Max(10f, lc.MaxDamage));
        }
        if (ev.Effect.Push > 0f)
            _balance.Push(ent.Owner, -CombatRules.Facing(ent.Comp) * ev.Effect.Push);
    }

    private static void AddPain(Entity e, float amount)
    {
        if (amount <= 0f || !e.Has<NerveComponent>()) return;
        e.Get<NerveComponent>().PendingPain += amount;
    }

    private Limb PickLimb(Entity e, string part)
    {
        int r = _random.Range(4);
        bool left = (r & 1) == 0;
        if (string.Equals(part, "Leg", StringComparison.OrdinalIgnoreCase)) return left ? Limb.LegL : Limb.LegR;
        if (string.Equals(part, "Arm", StringComparison.OrdinalIgnoreCase)) return left ? Limb.ArmL : Limb.ArmR;
        return r switch
        {
            0 => Limb.ArmL,
            1 => Limb.ArmR,
            2 => Limb.LegL,
            _ => Limb.LegR
        };
    }
}
