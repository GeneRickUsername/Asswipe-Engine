using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Hands;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Weapons;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Hands;
using Asswipe.Shared.Items;
using Asswipe.Shared.Prototypes.Combat;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Weapons;

namespace Asswipe.Client.Systems.Weapons.Handling;

/// <summary>
/// Keeps a magazine an item for as long as it is out of the gun. Dragged out, it stays in the off hand, or falls when that hand is full;
/// dragged up into the well or clicked onto it, the one in the off hand becomes the gun's.
/// </summary>
public sealed class MagazineHandlingSystem : EntitySystem
{
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private MagazineHoldSystem _hold = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -60; // after FirearmSystem has moved the parts, and has started and ended steps

    private static readonly QueryDescription Handlers = new QueryDescription().WithAll<MagazineHandlingComponent>();
    private static readonly QueryDescription Draggers = new QueryDescription().WithAll<HeldPartComponent, HeldFirearmComponent, FirearmComponent>().WithNone<MagazineHandlingComponent>();
    private readonly List<Entity> _scratch = new();

    private WeaponDefinitionPrototype? DefinitionOf(Entity gun) =>
        SkeletonHierarchy.IsAlive(gun) ? Proto.TryIndex<WeaponDefinitionPrototype>(gun.Get<WeaponItemComponent>().Weapon) : null;

    /// <summary>
    /// True when <paramref name="magEntity"/> fits <paramref name="def"/>: either its <see cref="MagazineItemComponent.Weapon"/>
    /// matches <c>def.ID</c> directly, OR <c>def.Mechanism.MagazineItem</c> is the same magazine prototype (so faction rifles
    /// sharing <c>M16Magazine</c> can freely detach, drop, pick up, and reinsert magazines).
    /// </summary>
    public static bool MagazineFits(Asswipe.Shared.YAML.PrototypeManager proto, Entity magEntity, in MagazineItemComponent mag, WeaponDefinitionPrototype def)
    {
        if (string.Equals(def.ID, mag.Weapon, StringComparison.OrdinalIgnoreCase)) return true;
        string? wantMagProto = def.Mechanism?.MagazineItem;
        if (string.IsNullOrEmpty(wantMagProto)) return false;
        if (magEntity.IsAlive() && magEntity.Has<SpawnedFromComponent>() &&
            string.Equals(magEntity.Get<SpawnedFromComponent>().Prototype, wantMagProto, StringComparison.OrdinalIgnoreCase))
            return true;
        if (proto.TryGetEntityPrototype(wantMagProto) is { } bp &&
            bp.Components.TryGetValue("MagazineItem", out var fields) &&
            proto.TryCreateComponent("MagazineItem", fields, bp.ID, out var built) &&
            built is MagazineItemComponent protoMag &&
            string.Equals(protoMag.Weapon, mag.Weapon, StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    // ------------------------------------------------------------------ a click on the well

    [Event]
    public void OnClicked(Entity<MagazineItemComponent> magazine, ref WeaponSocketClickedEvent ev)
    {
        if (ev.Handled || ev.Actor.Has<MagazineHandlingComponent>() || DefinitionOf(ev.Weapon) is not { Mechanism: not null } def
            || !MagazineFits(Proto, magazine.Owner, magazine.Comp, def)) return;
        ev.Handled = true;
        Begin(ev.Actor, magazine.Owner);
        ref var f = ref ev.Actor.Get<FirearmComponent>();
        if (!f.MagazineInserted)
        {
            Insert(ev.Actor);
            return;
        }
        // The one in the gun has to go first.
        f.ByHand = true;
        f.Intent.Step = FirearmStep.EjectMagazine;
    }

    private void Begin(Entity e, Entity magazine) =>
        AddComponent(e, new MagazineHandlingComponent { Magazine = magazine, Scale = magazine.Get<TransformComponent>().Scale });

    private static void Insert(Entity e)
    {
        ref var f = ref e.Get<FirearmComponent>();
        f.ByHand = true;
        f.HandRounds = e.Get<MagazineHandlingComponent>().Magazine.Get<MagazineItemComponent>().Rounds;
        f.Intent.Step = FirearmStep.InsertMagazine;
    }

    [Event]
    public void OnStep(ref FirearmStepEvent ev)
    {
        var e = ev.Owner;
        if (!ev.Completed || !e.Has<MagazineHandlingComponent>() || !e.Has<HeldFirearmComponent>()) return;
        if (ev.Step == FirearmStep.EjectMagazine)
        {
            if (DefinitionOf(e.Get<HeldFirearmComponent>().Item) is { Mechanism.HasCylinder: false } def) Out(e, def, e.Get<FirearmComponent>().HandRounds);
            Insert(e);
        }
        else if (ev.Step == FirearmStep.InsertMagazine) UseUp(e);
    }

    /// <summary>The magazine of the hand is the gun's now.</summary>
    private void UseUp(Entity e)
    {
        var magazine = e.Get<MagazineHandlingComponent>().Magazine;
        End(e);
        if (_hands.LetGo(e, magazine)) DespawnEntity(magazine);
    }

    // ------------------------------------------------------------------ parts dragged with the mouse

    [Event]
    public void OnReleased(Entity<WeaponItemComponent> gun, ref WeaponPartReleasedEvent ev)
    {
        var e = ev.Actor;
        if (DefinitionOf(gun.Owner) is not { Mechanism: { } m } def) return;
        ref var f = ref e.Get<FirearmComponent>();
        bool goesIn = e.Has<MagazineHandlingComponent>();
        if (goesIn)
        {
            f.ByHand = true;
            f.HandRounds = e.Get<MagazineHandlingComponent>().Magazine.Get<MagazineItemComponent>().Rounds;
        }
        else f.ByHand = !m.HasCylinder;
        if (goesIn) MagazineItemComponent.Offer(e.Get<MagazineHandlingComponent>().Magazine, f);
        var done = MechanismHandling.LetGo(ref f, m, ev.Part, ev.At);
        int rounds = f.HandRounds;
        f.ByHand = false;
        if (goesIn)
        {
            if (done == FirearmStep.InsertMagazine) UseUp(e);
            else End(e);
        }
        else if (done == FirearmStep.EjectMagazine && !m.HasCylinder) Out(e, def, rounds);
        if (done == FirearmStep.None) return;
        var step = new FirearmStepEvent(e, done, false);
        EventBus.Send(ref step);
    }

    /// <summary>A magazine that has left the gun: in the off hand, or on its way to the floor.</summary>
    private void Out(Entity e, WeaponDefinitionPrototype def, int rounds)
    {
        if (def.Mechanism?.MagazineItem is not { Length: > 0 } id) return;
        var item = Proto.SpawnFromPrototype(id);
        ref var mag = ref item.Get<MagazineItemComponent>();
        mag.Weapon = def.ID;
        mag.Rounds = rounds;
        mag.Receive(e.Get<FirearmComponent>());
        if (_hands.FreeHands(e) > 0 && _hands.Grip(e, item, HandsSystem.SelectFree(e, item)))
        {
            _hold.Lay(e, item);
            return;
        }
        var body = e.Get<TransformComponent>();
        Vector3 up = CombatMovementSystem.UpOf(e), ahead = Vector3.Transform(Vector3.UnitZ, body.Rotation) * DropAhead;
        item.Get<TransformComponent>().Position = body.Position + (ahead + up * DropFrom).ToDouble();
        AddComponent(item, new FloorItemComponent { Falling = true, To = new Landing(body.Position + ahead.ToDouble(), up), Gravity = HandReachSystem.Config(e).Gravity });
    }

    /// <summary>Where a magazine falls from that no hand is free for: in front of the body, about where the gun is (m).</summary>
    private const float DropAhead = 0.4f, DropFrom = 1.2f;

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Draggers, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            // Taking hold of the magazine in the off hand is taking hold of the gun's, as far out as it goes.
            var gun = e.Get<HeldFirearmComponent>().Item;
            if (e.Get<FirearmComponent>().MagazineInserted || DefinitionOf(gun) is not { Mechanism: { HasCylinder: false } m } || e.Get<HeldPartComponent>().Part != m.IndexOf(m.Magazine)) continue;
            var other = WeaponPartDragSystem.InOtherHand(e, gun);
            if (other != Entity.Null && other.Has<MagazineItemComponent>()) Begin(e, other);
        }

        _scratch.Clear();
        Core.World.Query(in Handlers, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
        {
            // Refused, or broken off: the gun was put away, or the magazine is gone from the hand.
            var handling = e.Get<MagazineHandlingComponent>();
            bool goesOn = e.Has<HeldFirearmComponent>() && e.Has<FirearmComponent>() &&
                (e.Has<HeldPartComponent>() || e.Get<FirearmComponent>() is { Busy: true } or { Intent.Step: not FirearmStep.None });
            if (!goesOn || !HandsSystem.All(e).Any(h => HandsSystem.Held(h) == handling.Magazine) || DefinitionOf(e.Get<HeldFirearmComponent>().Item) is not { Mechanism: { } m } def)
            {
                End(e);
                continue;
            }
            // Either the item is drawn or the gun's own magazine is.
            var f = e.Get<FirearmComponent>();
            bool inGun = !m.HasCylinder && !f.MagazineInserted && !MechanismHandling.MagazineAway(f, m);
            handling.Magazine.Get<TransformComponent>().Scale = inGun ? Vector3.Zero : handling.Scale;
        }
    }

    private void End(Entity e)
    {
        var handling = e.Get<MagazineHandlingComponent>();
        if (SkeletonHierarchy.IsAlive(handling.Magazine)) handling.Magazine.Get<TransformComponent>().Scale = handling.Scale;
        if (e.Has<FirearmComponent>())
        {
            ref var f = ref e.Get<FirearmComponent>();
            // Without the magazine there is nothing to put in.
            if (f.ByHand && f.Step == FirearmStep.InsertMagazine) f.Step = FirearmStep.None;
            f.ByHand = false;
        }
        RemoveComponent<MagazineHandlingComponent>(e);
    }
}
