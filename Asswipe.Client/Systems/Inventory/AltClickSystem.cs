using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Editor;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Items;
using Asswipe.Shared.Machines;
using Silk.NET.Maths;
using Asswipe.Client.Systems.Combat;

namespace Asswipe.Client.Systems.Inventory;

/// <summary>
/// Alt takes the mouse: while it is held a click is an interaction, not an attack. Clicking a thing on the floor within
/// arm's reach takes it in the active hand (a free hand is needed); a worn container (belt, holster) puts the weapon in hand away, or draws what it holds when the hand is empty; clicking
/// the floor with something in hand drops it there; clicking a machine starts operating it (and Alt-click again steps away); clicking nothing else does nothing. X switches the active hand. The same operations the AI uses
/// (<see cref="Asswipe.Client.Systems.Combat.CombatActionSystem.TryPickUp"/>, draw and stow), with no menu.
/// </summary>
public sealed class AltClickSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -59;

    /// <summary>How near (m) the cursor's line must pass to a worn slot to pick it.</summary>
    public const float WornRadius = 0.3f;

    /// <summary>How near (m) the cursor's line must pass to an item to pick it.</summary>
    public const float ClickRadius = 0.6f;

    private static readonly QueryDescription Players = new QueryDescription().WithAll<HandsComponent, CombatActionComponent, CombatMovementComponent>();
    private static readonly QueryDescription FloorItems = new QueryDescription().WithAll<FloorItemComponent, TransformComponent>();

    [Dependency] private CombatActionSystem _combat = default!;
    [Dependency] private WieldSystem _wield = default!;
    [Dependency] private HandsSystem _hands = default!;

    private Entity LocalPlayer()
    {
        Entity found = Entity.Null;
        Core.World.Query(in Players, (Entity e, ref CombatMovementComponent m) =>
        {
            if (found == Entity.Null && m.PlayerControlled) found = e;
        });
        return found;
    }

    /// <summary>How near (m) a bag must be to a body to count as worn by it.</summary>
    public const float WornBagReach = 1.5f;
    /// <summary>How close (m) the cursor must pass to a body's centre line to pick it.</summary>
    public const float BodyClickRadius = 0.5f;
    /// <summary>Pickpocketing takes this many times as long as taking from your own bag.</summary>
    public const float PickpocketTimeScale = 2f;

    private static readonly QueryDescription Bags = new QueryDescription().WithAll<InventoryGridComponent, TransformComponent>();
    private static readonly QueryDescription Bodies = new QueryDescription().WithAll<HandsComponent, TransformComponent>();

    private readonly HashSet<Entity> _open = new();

    /// <summary>What the player is in the middle of: opening a bag, or taking an item out (the hands are busy until it is done).</summary>
    private struct Pending { public Entity Bag, Item, Owner; public float Left; public bool Opening, FromBody; }
    private Pending _pending;

    public override void Update(float deltaTime)
    {
        if (_pending.Left > 0f)
        {
            _pending.Left -= deltaTime;
            if (_pending.Left <= 0f) FinishPending();
        }
        bool switchHand = InputActions.IsPressed(GameAction.SwitchHand);
        bool click = InputActions.IsDown(GameAction.Interact) && InputActions.IsPressed(GameAction.Attack);
        if (!switchHand && !click) return;
        if (_pending.Left > 0f) return;
        var player = LocalPlayer();
        if (player == Entity.Null) return;
        if (switchHand) _hands.SwitchHand(player);
        if (!click) return;

        // Operating a machine: Alt-click steps away from it (plain click is the hand on the controls).
        if (MachineInteraction.Operating(Core.World, player) != Entity.Null) { MachineInteraction.Exit(Core.World, player); return; }

        Entity target = Entity.Null;
        bool haveRay = EditorViewport.TryMouseRay(out var origin, out var dir);
        // A machine under the cursor: start operating it.
        if (haveRay && MachineUnderCursor(player, origin, dir, out var machine)) { MachineInteraction.TryEnter(Core.World, player, machine, out _); return; }
        if (haveRay)
        {
            float best = ClickRadius;
            Core.World.Query(in FloorItems, (Entity it, ref TransformComponent t) =>
            {
                Vector3 rel = (t.Position - origin).ToFloat();
                float along = Vector3.Dot(rel, dir);
                if (along < 0f) return;
                float miss = Vector3.Cross(dir, rel).Length();
                if (miss < best) { best = miss; target = it; }
            });
        }
        if (target != Entity.Null) { _wield.TryPickUp(player, target); return; }
        // A worn container (a belt slot, a holster): click it with a weapon in hand to put the weapon away, or with an empty
        // hand to draw what it holds. Clicking nothing does nothing.
        if (haveRay && WornSlotUnderCursor(player, origin, dir, out int slot)) { UseWornSlot(player, slot); return; }
        // A worn bag: open it (a free hand and a short wait), then take its items out one at a time.
        if (haveRay && BagUnderCursor(origin, dir, out var bag)) { UseBag(player, bag); return; }
        // Another body: take what they carry (their wielded weapon first), as a pickpocket.
        if (haveRay && BodyUnderCursor(player, origin, dir, out var body)) { UseBody(player, body); return; }
        // The floor: with something in hand, clicking the ground within reach drops it there.
        if (haveRay && GroundUnderCursor(player, origin, dir, out var ground)) _hands.DropHeld(player, ground);
    }

    private static readonly QueryDescription MachineQuery = new QueryDescription().WithAll<MachineComponent, TransformComponent>();

    /// <summary>The machine whose panel the cursor's line passes closest to (within its pick radius) and that the player may operate.</summary>
    private bool MachineUnderCursor(Entity player, Vector3D<double> origin, Vector3 dir, out Entity machine)
    {
        Entity found = Entity.Null;
        float best = float.MaxValue;
        Core.World.Query(in MachineQuery, (Entity e, ref MachineComponent m, ref TransformComponent t) =>
        {
            Vector3 rel = (MachineInteraction.PickPoint(in t, in m) - origin).ToFloat();
            if (Vector3.Dot(rel, dir) < 0f) return;
            float miss = Vector3.Cross(dir, rel).Length();
            if (miss <= m.PickRadius && miss < best) { best = miss; found = e; }
        });
        machine = found;
        return found != Entity.Null;
    }

    private bool BagUnderCursor(Vector3D<double> origin, Vector3 dir, out Entity bag)
    {
        Entity found = Entity.Null;
        float best = ClickRadius;
        Core.World.Query(in Bags, (Entity b, ref TransformComponent t) =>
        {
            Vector3 rel = (t.Position - origin).ToFloat();
            if (Vector3.Dot(rel, dir) < 0f) return;
            float miss = Vector3.Cross(dir, rel).Length();
            if (miss < best) { best = miss; found = b; }
        });
        bag = found;
        return found != Entity.Null;
    }

    /// <summary>Whoever wears a bag: the nearest body within <see cref="WornBagReach"/> of it.</summary>
    private Entity OwnerOf(Entity bag)
    {
        var at = bag.Get<TransformComponent>().Position;
        Entity owner = Entity.Null;
        double best = WornBagReach;
        Core.World.Query(in Bodies, (Entity b, ref TransformComponent t) =>
        {
            double d = (t.Position - at).Length;
            if (d < best) { best = d; owner = b; }
        });
        return owner;
    }

    /// <summary>The nearest other body the cursor's line passes close to, within arm's reach of the player.</summary>
    private bool BodyUnderCursor(Entity player, Vector3D<double> origin, Vector3 dir, out Entity body)
    {
        Entity found = Entity.Null;
        float best = BodyClickRadius;
        var self = player.Get<TransformComponent>().Position;
        Core.World.Query(in Bodies, (Entity b, ref TransformComponent t) =>
        {
            if (b == player || (t.Position - self).Length > WornBagReach) return;
            Vector3 rel = (t.Position + new Vector3D<double>(0, 0.9, 0) - origin).ToFloat();
            if (Vector3.Dot(rel, dir) < 0f) return;
            float miss = Vector3.Cross(dir, rel).Length();
            if (miss < best) { best = miss; found = b; }
        });
        body = found;
        return found != Entity.Null;
    }

    private void UseBody(Entity player, Entity body)
    {
        if (_hands.FreeHands(player) == 0) return;
        var item = _hands.StealableOf(body);
        if (item == Entity.Null) return;
        var size = item.Has<ItemComponent>() ? item.Get<ItemComponent>().Size : ItemSize.Medium;
        _pending = new Pending { Item = item, Owner = body, FromBody = true, Left = ItemRules.HandlingSeconds(size) * PickpocketTimeScale };
    }

    private void UseBag(Entity player, Entity bag)
    {
        // Hands must be free: nothing is opened or taken with a full hand (stow the weapon first).
        if (_hands.FreeHands(player) == 0) return;
        var owner = OwnerOf(bag);
        bool theirs = owner != Entity.Null && owner != player;
        float scale = theirs ? PickpocketTimeScale : 1f;
        ref var grid = ref bag.Get<InventoryGridComponent>();
        if (!_open.Contains(bag))
        {
            _pending = new Pending { Bag = bag, Owner = owner, Opening = true, Left = ItemRules.BagOpenSeconds(grid.OpenSize) * scale };
            return;
        }
        if (grid.Entries == null) return;
        foreach (var entry in grid.Entries)
        {
            if (!SkeletonHierarchy.IsAlive(entry.Item)) continue;
            var size = entry.Item.Has<ItemComponent>() ? entry.Item.Get<ItemComponent>().Size : ItemSize.Small;
            _pending = new Pending { Bag = bag, Item = entry.Item, Owner = owner, Left = ItemRules.HandlingSeconds(size) * scale };
            return;
        }
    }

    private void FinishPending()
    {
        var p = _pending;
        _pending = default;
        var player = LocalPlayer();
        if (player == Entity.Null || (!p.FromBody && !SkeletonHierarchy.IsAlive(p.Bag))) return;
        // Taking from someone else is pickpocketing: a hidden agility contest against the owner's observation, unless the owner
        // is down (knocked out or dead), when nothing is noticed. A failed contest ends the attempt.
        if (p.Owner != Entity.Null && p.Owner != player && !OwnerIsDown(p.Owner))
        {
            ref var random = ref player.Get<CombatActionComponent>().Random;
            var contest = AbilityContest.Roll(ref random, player, p.Owner, Ability.Agility);
            // The pickpocket sees their own roll against "??": the owner's observation stays hidden.
            var shown = new ContestRollEvent { Kind = ContestKind.Skill, First = player, Second = p.Owner, FirstValue = contest.ActorRoll, SecondValue = contest.DefenderRoll, HideSecond = true };
            EventBus.Send(ref shown);
            if (!contest.ActorWins) return;
        }
        if (p.FromBody)
        {
            // The pickpocket landed: the item leaves the owner's hands and belt and is taken into the thief's.
            if (!SkeletonHierarchy.IsAlive(p.Item) || _hands.StealableOf(p.Owner) != p.Item) return;
            if (_hands.FreeHands(player) == 0) return;
            _hands.Release(p.Owner, p.Item);
            _wield.TakeIntoHand(player, p.Item);
            return;
        }
        if (p.Opening) { _open.Add(p.Bag); return; }
        if (!SkeletonHierarchy.IsAlive(p.Item) || !bagHas(p.Bag, p.Item)) return;
        if (!_wield.TakeIntoHand(player, p.Item)) return;
        ref var grid = ref p.Bag.Get<InventoryGridComponent>();
        grid.Entries?.RemoveAll(x => x.Item == p.Item);
        grid.Grid = null;
        if (grid.Entries != null) foreach (var x in grid.Entries) grid.GridOf().Fill(x.X, x.Y, x.W, x.H, true);

        static bool bagHas(Entity bag, Entity item) => bag.Get<InventoryGridComponent>().Entries?.Exists(x => x.Item == item) == true;
    }

    private static bool OwnerIsDown(Entity owner) =>
        owner.Has<DeadComponent>() || (owner.Has<HitReactionComponent>() && owner.Get<HitReactionComponent>().KnockedDown);

    /// <summary>Where the cursor's line meets the ground (the plane at the feet), within arm's reach of the player.</summary>
    private static bool GroundUnderCursor(Entity player, Vector3D<double> origin, Vector3 dir, out Vector3D<double> point)
    {
        point = default;
        if (!player.Has<TransformComponent>() || dir.Y > -1e-3f) return false;
        var feet = player.Get<TransformComponent>().Position;
        double t = (feet.Y - origin.Y) / dir.Y;
        if (t <= 0) return false;
        point = new Vector3D<double>(origin.X + dir.X * t, feet.Y, origin.Z + dir.Z * t);
        return (point - feet).Length <= Asswipe.Client.Systems.Combat.WieldSystem.PickupReach;
    }

    private bool WornSlotUnderCursor(Entity player, Vector3D<double> origin, Vector3 dir, out int slotIndex)
    {
        slotIndex = -1;
        if (!player.Has<HolsterComponent>() || !player.Has<TransformComponent>()) return false;
        var rot = player.Get<TransformComponent>().Rotation;
        var slots = player.Get<HolsterComponent>().Slots;
        float best = WornRadius;
        for (int i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            if (!Asswipe.Client.Systems.Combat.HolsterSystem.TryBone(player, string.IsNullOrWhiteSpace(slot.Bone) ? "hips" : slot.Bone, out var bone)) continue;
            var at = SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation() + Vector3.Transform(slot.Position, rot).ToDouble();
            Vector3 rel = (at - origin).ToFloat();
            if (Vector3.Dot(rel, dir) < 0f) continue;
            float miss = Vector3.Cross(dir, rel).Length();
            if (miss < best) { best = miss; slotIndex = i; }
        }
        return slotIndex >= 0;
    }

    private void UseWornSlot(Entity player, int slotIndex)
    {
        if (_wield.IsArmed(player))
        {
            // A full container refuses: with no slot for the weapon in hand it stays in the hand.
            var held = player.Get<HandsComponent>();
            var slotOf = player.Get<HolsterComponent>().Assigned;
            if (slotOf != null && held.Current >= 0 && held.Current < slotOf.Length && slotOf[held.Current] < 0) return;
            _wield.RequestStow(player);
            return;
        }
        // Empty hand: draw the weapon this slot holds.
        ref var l = ref player.Get<HandsComponent>();
        var assigned = player.Get<HolsterComponent>().Assigned;
        if (assigned == null) return;
        for (int i = 0; i < l.Count && i < assigned.Length; i++)
            if (assigned[i] == slotIndex && l.IdAt(i) is { } id) { _wield.RequestDraw(player, id); return; }
    }
}
