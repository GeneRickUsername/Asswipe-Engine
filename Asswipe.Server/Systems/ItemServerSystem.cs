using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Networking;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Machines;
using Asswipe.Shared.Events.Cars;
using Asswipe.Shared.Items;
using Asswipe.Shared.Systems.Items;
using Asswipe.Shared.Systems.Skills;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Inventory;
using Asswipe.Shared.Systems.Gravity;
using LiteNetLib;
using Silk.NET.Maths;

namespace Asswipe.Server.Systems;

/// <summary>
/// The server's items. It makes every kit and bag's contents, gives each item its <see cref="ItemPlacementComponent"/>, and
/// decides the moves clients report (<see cref="ItemPlacements.Allowed"/>, <see cref="ItemContests"/>). It has no skeletons:
/// where an item sits on a body is the clients' business.
/// </summary>
public sealed class ItemServerSystem : EntitySystem
{
    [Dependency] private SkillSystem _skills = default!;
    [Dependency] private ServerEntityManager _entities = default!;
    [Dependency] private ServerNetworkManager _network = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;
    [Dependency] private GravitySystem _gravity = default!;
    [Dependency] private TossSystem _tosses = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 102;

    private static readonly QueryDescription Unplaced = new QueryDescription().WithAll<ReplicatedTag, TransformComponent>()
        .WithAny<ItemComponent, WeaponItemComponent, FloorItemComponent, ArmorPieceComponent>().WithNone<ItemPlacementComponent, CombatMovementComponent>();
    private static readonly QueryDescription Undressed = new QueryDescription().WithAll<ReplicatedTag, CombatMovementComponent>()
        .WithAny<LoadKitComponent, StartingWeaponComponent>().WithNone<KitGivenComponent>();
    private static readonly QueryDescription Unfilled = new QueryDescription().WithAll<ReplicatedTag, PopulateContainerComponent, ItemPlacementComponent>()
        .WithAny<InventoryGridComponent, ContainerComponent>();
    private static readonly QueryDescription Placed = new QueryDescription().WithAll<ItemPlacementComponent, TransformComponent>();

    private readonly List<Entity> _scratch = new();
    /// <summary>The last grab off the floor of each item, for contests.</summary>
    private readonly Dictionary<Entity, (Entity By, TimeSpan At)> _grabs = new();

    private NetworkClock Clock => Core.NetworkMessageManager.Clock;

    public override void RegisterSystem()
    {
        Core.NetworkMessageManager.Subscribe<ItemActionMessage>(OnAction);
        Core.NetworkMessageManager.Subscribe<ActiveHandMessage>(OnActiveHand);
    }

    public override void Update(float deltaTime)
    {
        foreach (var item in Collect(Unplaced)) PlaceOnFloor(item, item.Get<TransformComponent>().Position, Here(item.Get<TransformComponent>().Position));
        foreach (var body in Collect(Undressed)) GiveKit(body);
        foreach (var bag in Collect(Unfilled)) Fill(bag);

        // Carried items go where their carrier goes, so they stay in view with it.
        Core.World.Query(in Placed, (Entity item, ref ItemPlacementComponent placement, ref TransformComponent transform) =>
        {
            if (placement.Kind == PlacementKind.Floor || ItemPlacements.Root(item) is var root && (root == item || !root.Has<TransformComponent>())) return;
            var at = root.Get<TransformComponent>();
            if (placement.Kind == PlacementKind.Hand && root.Has<GhostBodyComponent>())
            {
                // The living can't see whose hand it is in, so they are told where it is.
                at.Position = GhostBodyComponent.HandAt(at, BitOperations.TrailingZeroCount(placement.Hands));
                if (transform.Position != at.Position) Dirty<TransformComponent>(item);
            }
            transform.Position = at.Position;
        });

        if (_grabs.Count == 0) return;
        foreach (var item in _grabs.Where(g => !g.Key.IsAlive() || Clock.Now - g.Value.At > TimeSpan.FromSeconds(5)).Select(g => g.Key).ToList())
            _grabs.Remove(item);
    }

    private List<Entity> Collect(QueryDescription query)
    {
        _scratch.Clear();
        Core.World.Query(in query, (Entity e) => _scratch.Add(e));
        return _scratch.ToList();
    }

    // ------------------------------------------------------------------ placing

    private void Place(Entity item, ItemPlacementComponent to)
    {
        to.Slot ??= string.Empty;
        if (item.Has<ItemPlacementComponent>())
        {
            to.Revision = item.Get<ItemPlacementComponent>().Revision + 1;
            item.Set(to);
            DirtyReliable<ItemPlacementComponent>(item);
        }
        else
        {
            to.Revision = 1;
            AddComponent(item, to);
        }
    }

    /// <summary>Lying right there.</summary>
    private Landing Here(Vector3D<double> at) => new(at, _gravity.UpAt(at));

    private void PlaceOnFloor(Entity item, Vector3D<double> at, Landing to)
    {
        Place(item, ItemPlacementComponent.OnFloor(at, to));
        // Clients make it fall; here it has already landed. Added quietly, so it isn't sent over a client's falling item.
        item.Get<TransformComponent>().Position = to.Rest;
        if (to.Above(at) > 0.0 && !item.Has<FloorItemComponent>()) item.Add(new FloorItemComponent { To = to });
    }

    /// <summary>A car knocked it away.</summary>
    [Event]
    public void OnCarStruck(Entity<ItemPlacementComponent> item, ref CarStruckItemEvent ev)
    {
        var from = item.Owner.Get<TransformComponent>().Position;
        if (item.Owner.Get<ItemPlacementComponent>().Kind != PlacementKind.Floor || _tosses.Fly(from, ev.Flies, ev.Slot) is not var (to, rise)) return;
        Place(item.Owner, ItemPlacementComponent.OnFloor(from, to) with { Rise = rise });
        item.Owner.Get<TransformComponent>().Position = to.Rest;
        if (item.Owner.Has<FloorItemComponent>()) item.Owner.Get<FloorItemComponent>().To = to;
    }

    /// <summary>Something new, loose at its transform: into a hand of a body if that is free, else it falls.</summary>
    [Event]
    public void OnBoardItem(ref BoardItemMadeEvent ev)
    {
        if (!Core.IsServer) return;
        var (item, actor) = (ev.Item, ev.Actor);
        uint used = ItemPlacements.HandsUsed(Core.World, actor);
        int count = actor == Entity.Null ? 0 : ItemPlacements.HandCount(actor), hand = ev.Hand;
        if (hand == BoardItemMadeEvent.AnyHand) hand = Enumerable.Range(0, count).FirstOrDefault(i => (used >> i & 1) == 0, BoardItemMadeEvent.NoHand);
        ref var t = ref item.Get<TransformComponent>();
        if (hand >= 0 && hand < count && (used >> hand & 1) == 0)
        {
            t.Rotation = Quaternion.Identity;
            Register(item, new ItemPlacementComponent { Kind = PlacementKind.Hand, Holder = actor, Hands = 1u << hand });
            return;
        }
        var (at, to) = (t.Position, _gravity.Land(t.Position));
        Register(item, ItemPlacementComponent.OnFloor(at, to));
        item.Get<TransformComponent>().Position = to.Rest;
    }

    private Entity Register(Entity item, ItemPlacementComponent placement)
    {
        if (!item.Has<TransformComponent>()) item.Add(new TransformComponent { Rotation = Quaternion.Identity, Scale = Vector3.One });
        Place(item, placement);
        _entities.RegisterReplicated(item);
        return item;
    }

    // ------------------------------------------------------------------ kits and bags

    private void GiveKit(Entity body)
    {
        body.Add(new KitGivenComponent());
        if (body.Has<StartingWeaponComponent>() && Proto.TryIndex<Asswipe.Shared.Prototypes.Combat.CombatWeaponPrototype>(body.Get<StartingWeaponComponent>().Weapon) is { } starting)
        {
            uint hands = starting.TwoHanded ? 0b11u : 1u << ItemPlacements.ActiveHand(body);
            Register(ItemFactory.SpawnWeapon(Proto, Core.World, starting, 0), new ItemPlacementComponent { Kind = PlacementKind.Hand, Holder = body, Hands = hands });
        }
        if (!body.Has<LoadKitComponent>() || body.Get<LoadKitComponent>().Inventory is not { IsValid: true } id) return;
        if (Proto.TryIndex<InventoryPrototype>(id.Id!) is not { } kit) { LogWarning($"Kit '{id.Id}' does not exist."); return; }

        var worn = new Dictionary<string, Entity>(StringComparer.Ordinal);
        foreach (var entry in kit.Armor)
        {
            if (string.IsNullOrEmpty(entry.Item)) continue;
            var piece = Proto.SpawnFromPrototype(entry.Item);
            if (!SkeletonHierarchy.IsAlive(piece)) continue;
            if (!piece.Has<ArmorPieceComponent>())
            {
                LogWarning($"Kit '{kit.ID}': '{entry.Item}' is not an armor piece.");
                DespawnEntity(piece);
                continue;
            }
            if (string.IsNullOrEmpty(piece.Get<ArmorPieceComponent>().Name)) piece.Get<ArmorPieceComponent>().Name = entry.Item;
            worn[entry.Socket] = Register(piece, new ItemPlacementComponent { Kind = PlacementKind.Worn, Holder = body, Slot = entry.Socket });
        }
        foreach (var entry in kit.Items)
        {
            if (string.IsNullOrEmpty(entry.Item)) continue;
            if (!worn.TryGetValue(entry.Container, out var container) || !container.Has<ContainerComponent>() ||
                !container.Get<ContainerComponent>().Slots.Any(slot => slot.Name == entry.Slot))
            {
                LogWarning($"Kit '{kit.ID}': no slot '{entry.Slot}' at '{entry.Container}' for '{entry.Item}'.");
                continue;
            }
            var item = ItemFactory.WeaponOf(Proto, entry.Item) is { } weapon
                ? ItemFactory.SpawnWeapon(Proto, Core.World, weapon, entry.Count) : Proto.SpawnFromPrototype(entry.Item);
            if (SkeletonHierarchy.IsAlive(item))
                Register(item, new ItemPlacementComponent { Kind = PlacementKind.Slot, Holder = container, Slot = entry.Slot });
        }
    }

    private void Fill(Entity bag)
    {
        if (bag.Get<PopulateContainerComponent>().Done) return;
        bag.Get<PopulateContainerComponent>().Done = true;
        foreach (var id in bag.Get<PopulateContainerComponent>().Items ?? [])
        {
            var item = Proto.SpawnFromPrototype(id);
            if (!SkeletonHierarchy.IsAlive(item)) continue;
            var size = ItemPlacements.Size(item);
            var weapon = item.Has<WeaponItemComponent>() ? Proto.TryIndex<Asswipe.Shared.Prototypes.Combat.CombatWeaponPrototype>(item.Get<WeaponItemComponent>().Weapon) : null;
            bool grid = bag.Has<InventoryGridComponent>();
            if (!grid && ItemPlacements.FreeSlot(bag, item, weapon, slot => ItemPlacements.In(Core.World, bag).Any(other => other.Get<ItemPlacementComponent>().Slot == slot.Name)) is { } free)
                Register(item, new ItemPlacementComponent { Kind = PlacementKind.Slot, Holder = bag, Slot = free.Name });
            else if (grid && ItemPlacements.GridOf(Core.World, bag).TryPlace(size.CellsWide, size.CellsHigh, out int x, out int y))
                Register(item, new ItemPlacementComponent { Kind = PlacementKind.Grid, Holder = bag, X = x, Y = y });
            else
            {
                var at = bag.Get<TransformComponent>().Position;
                Register(item, ItemPlacementComponent.OnFloor(at, Here(at)));
                item.Get<TransformComponent>().Position = at;
            }
        }
    }

    /// <summary>A holder is going: what its hands hold drops where it stood, the rest goes with it. A ghost's bag is emptied out too.</summary>
    [Event]
    public void OnHolderDeleted(ref EntityBeforeDeletedEvent ev)
    {
        if (!Core.IsServer) return;
        var holder = ev.Entity;
        var root = ItemPlacements.Root(holder);
        var at = root.Has<TransformComponent>() ? root.Get<TransformComponent>().Position : default;
        bool ghost = root.Has<GhostBodyComponent>();
        var to = ghost ? _gravity.Land(at) : Here(at); // a ghost has no feet: the floor
        foreach (var item in ItemPlacements.In(Core.World, holder))
        {
            if (item.Get<ItemPlacementComponent>().Kind == PlacementKind.Hand || ghost && holder != root)
                PlaceOnFloor(item, ghost ? at : at + to.Up.ToDouble(), to);
            else _entities.DespawnReplicated(this, item);
        }
    }

    // ------------------------------------------------------------------ what clients do

    private ClientSession? SessionOf(NetPeer? peer) => peer == null ? null : _network.ActiveSessions.FirstOrDefault(s => s.Peer == peer);
    /// <summary>What moves items for the player: its body, or its ghost if that has hands.</summary>
    internal static Entity ActorOf(ClientSession session) => SkeletonHierarchy.IsAlive(session.PlayerEntity) ? session.PlayerEntity
        : SkeletonHierarchy.IsAlive(session.GhostEntity) && session.GhostEntity.Get<GhostBodyComponent>().Admin ? session.GhostEntity : Entity.Null;
    private uint IdOf(Entity e) => _registry.TryGetNetId(e, out var id) ? id.Id : 0u;
    private Entity Find(uint id) => id != 0 && _registry.TryGetEntity(new NetEntity(id), out var e) && e.IsAlive() ? e : Entity.Null;

    private void OnActiveHand(NetPeer? peer, ActiveHandMessage message)
    {
        if (SessionOf(peer) is not { } session || ActorOf(session) is var body && (body == Entity.Null || message.Index >= ItemPlacements.HandCount(body))) return;
        var state = new ActiveHandStateComponent { Index = message.Index };
        if (!body.Has<ActiveHandStateComponent>()) AddComponent(body, state);
        else
        {
            body.Set(state);
            DirtyReliable<ActiveHandStateComponent>(body);
        }
    }

    private void OnAction(NetPeer? peer, ItemActionMessage message)
    {
        if (SessionOf(peer) is not { } session) return;
        var item = Find(message.Item);
        string reason = Decide(session, item, message);
        Core.NetworkMessageManager.SendMessage(peer!, new ItemReplyMessage
        {
            Sequence = message.Sequence,
            Item = message.Item,
            Accepted = reason.Length == 0,
            Revision = SkeletonHierarchy.IsAlive(item) && item.Has<ItemPlacementComponent>() ? item.Get<ItemPlacementComponent>().Revision : 0,
            Reason = reason
        }, DeliveryMethod.ReliableOrdered);
    }

    /// <summary>Makes the move, or says why not.</summary>
    private string Decide(ClientSession session, Entity item, in ItemActionMessage message)
    {
        var actor = ActorOf(session);
        if (!SkeletonHierarchy.IsAlive(item) || !item.Has<ItemPlacementComponent>()) return "It's gone.";
        if (!NetworkClock.Plausible(message.At, Clock.Now, TimeSpan.FromMilliseconds(session.Peer.Ping * 2))) return "Your clock is off.";
        if (_network.ActiveSessions.Any(s => s.PlayerEntity == item)) return "Someone is in that.";

        var to = new ItemPlacementComponent
        {
            Kind = message.Kind, Holder = Find(message.Holder), Slot = message.Slot, Hands = message.Hands, X = message.X, Y = message.Y,
            Position = message.Position, Rest = message.Rest, Up = message.Up
        };
        if (!ItemPlacements.Allowed(Core.World, actor, item, to, ItemFactory.HandsNeeded(Proto, item), Find(message.Drawn), out var reason)) return reason;

        var carrier = ItemPlacements.Carrier(item);
        bool offFloor = message.From == 0;
        if (offFloor && carrier != Entity.Null && carrier != actor)
        {
            if (!WinsContest(actor, carrier, item, message.At)) return "They got it.";
            _grabs[item] = (actor, message.At);
        }
        else if (IdOf(carrier) != message.From) return "It isn't there any more.";
        else if (carrier != Entity.Null && carrier != actor)
        {
            if (carrier.Has<GhostBodyComponent>() && !actor.Has<GhostBodyComponent>()) return "A ghost has it.";
            if (ItemContests.CanNoticePickpocket(carrier))
            {
                var random = SharedRolls.For(Clock.RollSeed, message.At, IdOf(actor), message.Item, RollPurpose.Pickpocket);
                bool active = item.Get<ItemPlacementComponent>() is { Kind: PlacementKind.Hand } held && (held.Hands >> ItemPlacements.ActiveHand(carrier) & 1) != 0;
                bool taken = ItemContests.Pickpocket(ref random, actor, carrier, active, out _, out _);
                _skills.PracticePickpocket(actor, carrier);
                if (!taken) return "They noticed.";
            }
        }
        else if (offFloor) _grabs[item] = (actor, message.At);

        if (to.Kind == PlacementKind.Gone) _entities.DespawnReplicated(this, item);
        else if (to.Kind == PlacementKind.Floor) PlaceOnFloor(item, to.Position, to.Landing);
        else Place(item, to);
        return string.Empty;
    }

    /// <summary>Someone else took it off the floor first by arrival. Close enough in time, they roll for it.</summary>
    private bool WinsContest(Entity actor, Entity holder, Entity item, TimeSpan at)
    {
        if (item.Get<ItemPlacementComponent>().Kind != PlacementKind.Hand || !_grabs.TryGetValue(item, out var grab) || grab.By != holder ||
            (at - grab.At).Duration() > ItemContests.Window) return false;
        bool actorFirst = at < grab.At;
        var (first, second) = actorFirst ? (actor, holder) : (holder, actor);
        var random = SharedRolls.For(Clock.RollSeed, actorFirst ? at : grab.At, IdOf(first), IdOf(item), RollPurpose.ContestedGrab);
        var result = ItemContests.Grab(ref random, second, first);
        var shown = new GrabContestMessage { First = IdOf(first), Second = IdOf(second), FirstRoll = result.DefenderRoll, SecondRoll = result.ActorRoll };
        foreach (var session in _network.ActiveSessions) Core.NetworkMessageManager.SendMessage(session.Peer, shown);
        return result.ActorWins != actorFirst;
    }
}
