using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Client.Systems.Audio;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Items;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.Events.Body;
using Asswipe.Shared.Events.Hands;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Hands;

public sealed class HandReachSystem : EntitySystem
{
    [Dependency] private AttachedPickupSystem _attached = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private LooseBodySystem _bodies = default!;
    [Dependency] private SoundSystem _sound = default!;
    private readonly QueryDescription _query = new QueryDescription().WithAll<HandReachComponent, TransformComponent>();
    private readonly List<Entity> _owners = new();
    private readonly QueryDescription _slots = new QueryDescription().WithAll<ContainerComponent>();
    private readonly QueryDescription _bags = new QueryDescription().WithAll<InventoryGridComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -55;

    internal static HandRigComponent Config(Entity e) => e.Has<HandRigComponent>() ? e.Get<HandRigComponent>() : new();

    private static bool WithinReach(Entity e, Vector3D<double> point) =>
        e.Has<TransformComponent>() && (point - e.Get<TransformComponent>().Position).Length <= Config(e).Reach;

    private readonly QueryDescription _holsters = new QueryDescription().WithAll<HolsterComponent>();

    private static bool WorldItem(Entity item) => !item.Has<CarriedUnseenComponent>() && !item.Has<StoredMeshComponent>() &&
        (!item.Has<ArmorPieceComponent>() || !SkeletonHierarchy.IsAlive(item.Get<ArmorPieceComponent>().Wearer)) &&
        item.Has<TransformComponent>() && !item.Has<ParentComponent>() &&
        (item.Has<FloorItemComponent>() ? !item.Get<FloorItemComponent>().Falling : item.Has<ItemComponent>() || item.Has<ArmorPieceComponent>() || item.Has<ContainerComponent>() || item.Has<CarTankComponent>());

    /// <summary>
    /// Collects every entity currently referenced inside any container slot, bag grid, or holster in a single ECS pass.
    /// Pair with <see cref="Loose(Entity, HashSet{Entity})"/> for O(1) per-item checks in batch scans (AI weapon search, Alt-click).
    /// </summary>
    public void CollectStoredItems(HashSet<Entity> stored)
    {
        stored.Clear();
        Core.World.Query(in _slots, (Entity _, ref ContainerComponent c) =>
        {
            if (c.Slots == null) return;
            for (int i = 0; i < c.Slots.Count; i++)
            {
                var it = c.Slots[i].Item;
                if (it != Entity.Null) stored.Add(it);
            }
        });
        Core.World.Query(in _bags, (Entity _, ref InventoryGridComponent grid) =>
        {
            if (grid.Entries == null) return;
            for (int i = 0; i < grid.Entries.Count; i++)
            {
                var it = grid.Entries[i].Item;
                // Items hidden via BagGridSystem.Hide already fail WorldItem() in O(1), so skip hashing 6,000+ corpse-bag items.
                if (it != Entity.Null && SkeletonHierarchy.IsAlive(it) && !it.Has<StoredMeshComponent>()) stored.Add(it);
            }
        });
        Core.World.Query(in _holsters, (Entity _, ref HolsterComponent holster) =>
        {
            if (holster.Slots == null) return;
            for (int i = 0; i < holster.Slots.Count; i++)
            {
                var it = holster.Slots[i].Storage.Item;
                if (it != Entity.Null) stored.Add(it);
            }
        });
    }

    /// <summary>O(1) loose check against a pre-collected <see cref="CollectStoredItems"/> set.</summary>
    public bool Loose(Entity item, HashSet<Entity> stored) =>
        SkeletonHierarchy.IsAlive(item) && WorldItem(item) && !stored.Contains(item);

    public bool Loose(Entity item)
    {
        if (!SkeletonHierarchy.IsAlive(item) || !WorldItem(item)) return false;
        // Containers also store references without a transform parent.
        bool stored = false;
        Core.World.Query(in _slots, (Entity _, ref ContainerComponent c) =>
        {
            if (stored || c.Slots == null) return;
            for (int i = 0; i < c.Slots.Count; i++) if (c.Slots[i].Item == item) { stored = true; return; }
        });
        if (stored) return false;
        Core.World.Query(in _bags, (Entity _, ref InventoryGridComponent grid) =>
        {
            if (stored || grid.Entries == null) return;
            for (int i = 0; i < grid.Entries.Count; i++) if (grid.Entries[i].Item == item) { stored = true; return; }
        });
        if (stored) return false;
        Core.World.Query(in _holsters, (Entity _, ref HolsterComponent holster) =>
        {
            if (stored || holster.Slots == null) return;
            for (int i = 0; i < holster.Slots.Count; i++) if (holster.Slots[i].Storage.Item == item) { stored = true; return; }
        });
        return !stored;
    }

    public static bool Busy(Entity e) => e.Has<HandReachComponent>() && e.Get<HandReachComponent>().Busy;

    public static bool SwitchingHands(Entity e) => e.Has<HandReachComponent>() && e.Get<HandReachComponent>().SwitchingHands;

    public static bool BusyNonSwitch(Entity e) => Busy(e) && !SwitchingHands(e);

    /// <summary>Worn items are normally at waist or chest height. Measured from the torso, not the feet.</summary>
    public static double AttachedDistance(Entity actor, Vector3D<double> point) => ItemPlacements.TorsoDistance(actor, point);

    internal static bool CloseEnough(Entity actor, PickupSource source, Vector3D<double> point)
    {
        float range = Config(actor).Reach;
        return AttachedDistance(actor, point) <= range && (actor == source.Owner ||
            (actor.Get<TransformComponent>().Position - source.Owner.Get<TransformComponent>().Position).Length <= range);
    }

    public bool Interact(Entity actor, Entity target, PickupSource? source = null, int x = -1, int y = -1)
    {
        if (!SkeletonHierarchy.IsAlive(actor) || !actor.Has<TransformComponent>() || Busy(actor) ||
            !SkeletonHierarchy.IsAlive(target) || !ActRules.CanAct(actor)) return false;
        var hand = HandsSystem.Active(actor);
        var tool = HandsSystem.Held(hand);
        if (tool == Entity.Null || tool == target) return false;
        Vector3D<double> point;
        if (source is { } from)
        {
            if (!_attached.Locate(from, target, out point) || !CloseEnough(actor, from, point)) return false;
        }
        else
        {
            if (!SkeletonHierarchy.IsAlive(target) || !WorldItem(target)) return false;
            point = target.Get<TransformComponent>().Position;
            if (!ItemPlacements.InGrabRange(actor, point, out _, out _)) return false;
            if (!Loose(target)) return false;
        }
        float duration = Config(actor).ReachSeconds;
        if (source?.Action == PickupAction.Wear)
            duration = tool.Has<ContainerComponent>() ? tool.Get<ContainerComponent>().RemoveSeconds : 1f;
        else if (target.Has<ContainerComponent>() || target.Has<InventoryGridComponent>())
            duration = ItemRules.HandlingSeconds(tool.Has<ItemComponent>() ? tool.Get<ItemComponent>().Size : ItemSize.Small);
        var grips = HandsSystem.All(actor).Where(h => HandsSystem.Held(h) == tool).ToArray();
        AddComponent(actor, new HandReachComponent
        {
            Item = target, Grips = grips, Source = source, Duration = duration, Target = point,
            Interaction = new HeldInteraction(tool, hand, x, y)
        });
        return true;
    }

    /// <summary>Hands busy reaching for gear can't block or parry.</summary>
    [Event]
    public void OnCanAct(Entity<HandReachComponent> ent, ref CanActEvent ev)
    {
        if (ev.Cancelled) return;
        ev.Cancelled = ev.Kind == ActKind.Guard && ent.Comp.Busy;
    }

    public bool RequestHandSwitch(Entity actor)
    {
        if (!ActRules.CanAct(actor)) return false;
        var hands = HandsSystem.All(actor);
        var from = HandsSystem.Active(actor);

        // While looking down at hands (B), switch immediately with zero lockout so the other hand comes straight into focus.
        if (CloseLookView.Active(actor))
        {
            if (BusyNonSwitch(actor)) return false;
            if (SwitchingHands(actor)) actor.Get<HandReachComponent>() = default;
            return _hands.SwitchHand(actor);
        }

        // Full user control while switching hands: pressing X mid-switch reverses back (2 hands) or cycles target (3+ hands).
        if (Busy(actor))
        {
            if (!SwitchingHands(actor)) return false;
            var reach = actor.Get<HandReachComponent>();
            var grips = reach.Grips;
            if (grips == null || grips.Length < 2)
            {
                actor.Get<HandReachComponent>() = default;
                return _hands.SwitchHand(actor);
            }
            var validHands = hands.Where(HandsSystem.Valid).ToArray();
            if (validHands.Length < 2)
            {
                actor.Get<HandReachComponent>() = default;
                return false;
            }
            int targetIdx = Array.IndexOf(validHands, grips[1]);
            var nextTarget = validHands[(Math.Max(0, targetIdx) + 1) % validHands.Length];
            if (nextTarget == grips[0])
            {
                // Switched back to the original active hand mid-transition: cancel immediately and return smoothly to ready!
                actor.Get<HandReachComponent>() = default;
                return true;
            }
            reach.Grips = [grips[0], nextTarget];
            reach.Progress = 0f;
            actor.Get<HandReachComponent>() = reach;
            return true;
        }

        int index = Array.IndexOf(hands, from);
        for (int i = 1; i < hands.Length; i++)
        {
            var to = hands[(index + i) % hands.Length];
            if (!HandsSystem.Valid(to)) continue;
            var old = HandsSystem.Held(from);
            var next = HandsSystem.Held(to);
            bool Weapon(Entity item) => item != Entity.Null && item.Has<WeaponItemComponent>();
            if (!Weapon(old) && !Weapon(next)) return _hands.SwitchHand(actor);
            AddComponent(actor, new HandReachComponent
            {
                Grips = [from, to], Item = old, SwitchingHands = true, Duration = Config(actor).ReachSeconds
            });
            return true;
        }
        return false;
    }

    public bool Grab(Entity e, Entity item, PickupSource? source = null)
    {
        if (!SkeletonHierarchy.IsAlive(e) || e == item || Busy(e) || !e.Has<TransformComponent>() || !ActRules.CanAct(e)) return false;
        if (HandsSystem.Held(HandsSystem.Active(e)) != Entity.Null ||
            source?.Action is PickupAction.Wear or PickupAction.UseWorn or PickupAction.GridStore) return false;
        Vector3D<double> target;
        Quaternion targetRot = Quaternion.Identity;
        Quaternion rawWeaponRot = Quaternion.Identity;
        bool hasRot = false;
        float duration = Config(e).ReachSeconds;
        if (source is { } from)
        {
            if (!_attached.LocatePose(from, item, out target, out targetRot, out rawWeaponRot, out hasRot) ||
                !CloseEnough(e, from, target)) return false;
            duration = from.Action switch
            {
                PickupAction.Open => item.Get<InventoryGridComponent>().OpenSeconds,
                PickupAction.Close => MathF.Min(0.45f, item.Get<InventoryGridComponent>().OpenSeconds * 0.5f),
                PickupAction.RemoveWear => item.Has<ContainerComponent>() ? item.Get<ContainerComponent>().RemoveSeconds : 1f,
                _ when from.FromHand && from.Owner == e => Config(e).ReachSeconds,
                _ => ItemRules.HandlingSeconds(item.Has<ItemComponent>() ? item.Get<ItemComponent>().Size : ItemSize.Small)
            };
            if (from.Action == PickupAction.GridTake && !BagGridSystem.MayView(e, from.Owner, from.Bag)) return false;
            bool isGroundBag = BagGridSystem.IsGroundBag(from.Owner) || (from.Bag != Entity.Null && BagGridSystem.IsGroundBag(from.Bag));
            if (!isGroundBag && from.Owner != e && !e.Has<AdminGhostComponent>()) duration *= ItemRules.PickpocketTimeScale;
        }
        else
        {
            if (!SkeletonHierarchy.IsAlive(item) || !WorldItem(item)) return false;
            target = item.Get<TransformComponent>().Position;
            if (!ItemPlacements.InGrabRange(e, target, out _, out _)) return false;
            if (!Loose(item)) return false;
            // Compute a natural palm-down / palm-toward-item grip orientation so the wrist smoothly aligns during reach
            // instead of snapping awkwardly on attach!
            var up = CombatMovementSystem.UpOf(e);
            Vector3 toItem = (target - (e.Get<TransformComponent>().Position + (up * 1.15f).ToDouble())).ToFloat();
            Vector3 horiz = toItem - up * Vector3.Dot(toItem, up);
            Vector3 approachFwd = horiz.LengthSquared() > 1e-4f
                ? Vector3.Normalize(horiz)
                : Vector3.Transform(Vector3.UnitZ, e.Get<TransformComponent>().Rotation);
            bool lowPickup = Vector3.Dot(toItem, up) < -0.25f;
            Vector3 palmForward = lowPickup ? Vector3.Normalize(approachFwd * 0.65f - up * 0.76f) : approachFwd;
            Vector3 palmUp = lowPickup ? Vector3.Normalize(approachFwd * 0.76f + up * 0.65f) : up;
            targetRot = Asswipe.Client.Systems.Combat.HolsterSystem.LookRotation(palmForward, palmUp);
            hasRot = true;
        }
        var grips = HandsSystem.SelectFree(e, item);
        if (grips.Length == 0) return false;
        if (source?.Action is not (PickupAction.Open or PickupAction.Close))
        {
            var attempt = new AttemptPickupEvent(item, grips[0]);
            EventBus.Raise(e, ref attempt);
            if (attempt.Cancelled) return false;
        }
        if (!SkeletonHierarchy.IsAlive(e) ||
            (source is { } check ? !_attached.Locate(check, item, out _) : !Loose(item))) return false;
        // Two-phase belt/holster draw: dart rapidly onto the hilt (<= 0.16s) with aligned wrist rotation,
        // then spend the draw phase accelerating along the exact scabbard bore and whipping into ready.
        bool isBeltDraw = source is { Action: PickupAction.Grab, Slot: not null };
        float reachDur = isBeltDraw ? MathF.Min(0.16f, MathF.Max(0.09f, duration * 0.24f)) : duration;
        float drawDur = isBeltDraw ? Math.Clamp(duration - reachDur, 0.24f, 0.42f) : 0f;
        AddComponent(e, new HandReachComponent
        {
            Item = item, Target = target, TargetRotation = targetRot, HasTargetRotation = hasRot,
            RawWeaponRotation = rawWeaponRot, HasRawWeaponRotation = hasRot,
            Grips = grips, Source = source, Duration = reachDur, DrawDuration = drawDur
        });
        return true;
    }

    public bool DropHeld(Entity e, Vector3D<double> ground)
    {
        if (!SkeletonHierarchy.IsAlive(e) || Busy(e) || !WithinReach(e, ground) || !ActRules.CanAct(e)) return false;
        var item = HandsSystem.Held(HandsSystem.Active(e));
        if (item == Entity.Null || !SkeletonHierarchy.TryGetParent(item, out var primary)) return false;
        var grips = HandsSystem.All(e).Where(h => HandsSystem.Held(h) == item).OrderByDescending(h => h == primary).ToArray();
        if (grips.Length == 0 || grips[0] != primary) return false;
        AddComponent(e, new HandReachComponent { Item = item, Target = ground, Grips = grips, Dropping = true });
        return true;
    }

    public override void Update(float deltaTime)
    {
        _owners.Clear();
        Core.World.Query(in _query, (Entity e, ref HandReachComponent reach) => { if (reach.Busy) _owners.Add(e); });
        foreach (var e in _owners)
            if (SkeletonHierarchy.IsAlive(e) && Busy(e)) Step(e, deltaTime);
    }

    private void Step(Entity e, float dt)
    {
        // Pain, a knockout or death in the middle of a reach lets it go.
        if (!ActRules.CanAct(e))
        {
            e.Get<HandReachComponent>() = default;
            return;
        }
        var config = Config(e);
        var reach = e.Get<HandReachComponent>();
        if (reach.SwitchingHands)
        {
            var hands = reach.Grips!;
            bool validSwitch = HandsSystem.Active(e) == hands[0] && HandsSystem.Held(hands[0]) == reach.Item &&
                HandsSystem.Valid(hands[1]) && HandsSystem.All(e).Contains(hands[1]);
            reach.Progress += dt / MathF.Max(0.01f, reach.Duration);
            e.Get<HandReachComponent>() = validSwitch && reach.Progress < 1f ? reach : default;
            if (validSwitch && reach.Progress >= 1f) _hands.SwitchToHand(e, hands[1]);
            return;
        }
        if (reach.DrawingOut)
        {
            reach.Progress += dt / MathF.Max(0.05f, reach.DrawDuration);
            e.Get<HandReachComponent>() = reach.Progress < 1f ? reach : default;
            return;
        }
        if (reach.Returning)
        {
            reach.Progress -= dt / MathF.Max(float.Epsilon, config.ReturnSeconds);
            e.Get<HandReachComponent>() = reach.Progress > 0 ? reach : default;
            return;
        }

        var item = reach.Item;
        var expected = reach.Interaction?.Tool ?? (reach.Dropping ? item : Entity.Null);
        bool valid = SkeletonHierarchy.IsAlive(item) && reach.Grips!.All(h => HandsSystem.Valid(h)
            && HandsSystem.All(e).Contains(h) && HandsSystem.Held(h) == expected);
        if (valid && !reach.Dropping)
            valid = HandsSystem.Active(e) == (reach.Interaction?.Hand ?? reach.Grips![0]);
        if (valid && reach.Source is { } source)
        {
            valid = _attached.LocatePose(source, item, out reach.Target, out reach.TargetRotation, out reach.RawWeaponRotation, out reach.HasTargetRotation);
            reach.HasRawWeaponRotation = reach.HasTargetRotation;
        }
        else if (valid && !reach.Dropping)
        {
            valid = WorldItem(item);
            if (valid) reach.Target = item.Get<TransformComponent>().Position;
        }
        if (!valid || !(reach.Source is { } src ? CloseEnough(e, src, reach.Target)
            : reach.Dropping ? WithinReach(e, reach.Target)
            : ItemPlacements.InGrabRange(e, reach.Target, out _, out _)))
        {
            e.Get<HandReachComponent>() = default;
            return;
        }

        // Leave a full evaluation at contact before changing the hierarchy.
        bool contact = reach.Progress >= 1f;
        reach.Progress = Math.Clamp(reach.Progress + dt / MathF.Max(float.Epsilon, reach.Duration > 0 ? reach.Duration : config.ReachSeconds), 0f, 1f);
        reach.Returning = contact;
        e.Get<HandReachComponent>() = reach;
        if (!contact) return;

        if (reach.Interaction is { } use)
        {
            if (reach.Source == null && !Loose(item)) return;
            var interaction = new ItemInteractionEvent(e, use.Hand, use.Tool, item, reach.Source, use.X, use.Y);
            EventBus.Raise(item, ref interaction);
            if (!interaction.Handled && HandsSystem.Held(use.Hand) == use.Tool && SkeletonHierarchy.IsAlive(item))
                EventBus.Raise(use.Tool, ref interaction);
            var result = new AttachedPickupResultEvent(item, reach.Source?.Owner ?? e, interaction.Handled);
            EventBus.Raise(e, ref result);
        }
        else if (reach.Dropping)
        {
            if (!_hands.LetGo(e, item)) return;
            var up = CombatMovementSystem.UpOf(e);
            ref var itemTx = ref item.Get<TransformComponent>();
            itemTx.Position = reach.Target + (up * config.DropHeight).ToDouble();
            if (!_bodies.TryLoosen(item))
            {
                // Preserve the item's release yaw (plus subtle organic variance per drop) and lay flat onto the ground.
                var fwd = Vector3.Transform(Vector3.UnitZ, itemTx.Rotation);
                fwd -= up * Vector3.Dot(fwd, up);
                if (fwd.LengthSquared() < 1e-4f)
                {
                    fwd = Vector3.Transform(Vector3.UnitZ, e.Get<TransformComponent>().Rotation);
                    fwd -= up * Vector3.Dot(fwd, up);
                }
                fwd = fwd.LengthSquared() > 1e-4f ? Vector3.Normalize(fwd) : Vector3.UnitZ;
                uint h = (uint)(item.Id * 2654435761u ^ Environment.TickCount);
                float yawJitter = ((h & 0xFF) / 255f - 0.5f) * 0.65f;
                fwd = Vector3.Normalize(Vector3.Transform(fwd, Quaternion.CreateFromAxisAngle(up, yawJitter)));
                Vector3 right = Vector3.Normalize(Vector3.Cross(up, fwd));
                Vector3 flatFwd = Vector3.Normalize(Vector3.Cross(right, up));
                // Lay weapons/long items naturally on their side (rolled 90 deg around their length axis) so they rest flat.
                bool lieOnSide = item.Has<WeaponItemComponent>() || item.Has<Asswipe.Shared.Components.Weapons.WeaponAttachmentComponent>();
                var basis = new Matrix4x4(
                    right.X, right.Y, right.Z, 0f,
                    up.X, up.Y, up.Z, 0f,
                    flatFwd.X, flatFwd.Y, flatFwd.Z, 0f,
                    0f, 0f, 0f, 1f);
                Quaternion restRot = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis));
                if (lieOnSide)
                {
                    float sideSign = (h & 0x100) != 0 ? 1f : -1f;
                    restRot = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, sideSign * MathF.PI * 0.5f), restRot));
                }
                AddComponent(item, new FloorItemComponent
                {
                    Falling = true,
                    To = new Landing(reach.Target, up),
                    Gravity = config.Gravity,
                    RestRotation = restRot,
                    HasRestRotation = true,
                    TumbleAxis = right,
                    TumbleSpeed = 2.4f + ((h >> 9) & 0x3F) / 63f * 1.8f,
                });
            }
        }
        else
        {
            if (reach.Source is { } origin)
            {
                bool taken = _attached.Take(e, origin, item, reach.Grips!);
                var result = new AttachedPickupResultEvent(item, origin.Owner, taken);
                EventBus.Raise(e, ref result);
                if (!taken || origin.Action is PickupAction.Open or PickupAction.Close) return;

                // Enter Phase 2 (physical directional pull out of YOUR OWN belt loop or scabbard) instead of snapping to ready.
                // Never run a self-scabbard bore pull when looting a weapon from another character's holster.
                if (reach.DrawDuration > 0.01f && origin.Slot != null && origin.Owner == e)
                {
                    var up = CombatMovementSystem.UpOf(e);
                    var frame = PoseAuthoring.GetRigFrame(e);
                    var invRig = Quaternion.Inverse(frame.Rotation);
                    var weaponProto = item.Has<WeaponItemComponent>()
                        ? Proto.TryIndex<Asswipe.Shared.Prototypes.Combat.CombatWeaponPrototype>(item.Get<WeaponItemComponent>().Weapon)
                        : null;
                    // Compute the scabbard bore from the RAW stowed weapon rotation (not the hand-effector rotation!),
                    // while keeping DrawLocalRotation in hand-effector space so there is zero flip on parent transfer.
                    Quaternion handWorldRot = reach.HasTargetRotation ? Quaternion.Normalize(reach.TargetRotation) : frame.Rotation;
                    Quaternion boreRefRot = reach.HasRawWeaponRotation ? Quaternion.Normalize(reach.RawWeaponRotation) : handWorldRot;
                    DrawPhysics.ComputeBore(boreRefRot, up, weaponProto, out var drawAxis, out float drawLen, out bool isBlade);

                    var phase2 = e.Get<HandReachComponent>();
                    phase2.Returning = false;
                    phase2.DrawingOut = true;
                    phase2.Progress = 0f;
                    phase2.DrawAxis = drawAxis;
                    phase2.DrawLength = drawLen;
                    phase2.DrawLocalOrigin = Vector3.Transform((reach.Target - frame.Origin).ToFloat(), invRig);
                    phase2.DrawLocalRotation = Quaternion.Normalize(Quaternion.Concatenate(handWorldRot, invRig));
                    phase2.DrawLocalAxis = Vector3.Normalize(Vector3.Transform(drawAxis, invRig));
                    phase2.DrawMassKg = weaponProto?.MassKg > 0.1f ? weaponProto.MassKg : 1.2f;
                    phase2.DrawIsBlade = isBlade;
                    e.Get<HandReachComponent>() = phase2;

                    if (isBlade) _sound.PlayOn(e, "BladeUnsheathe", 0.65f, 1.05f);
                }
            }
            else if (!Loose(item) || !_hands.Grip(e, item, reach.Grips!)) return;
            var pickup = new ItemPickedUpEvent(item, reach.Grips![0]);
            EventBus.Raise(e, ref pickup);
        }
    }
}
