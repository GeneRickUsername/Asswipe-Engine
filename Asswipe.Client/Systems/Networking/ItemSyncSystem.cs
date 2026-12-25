using Arch.Core.Extensions;
using Asswipe.Client.Components;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Admin;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.AI;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Hands;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Data.Gravity;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Gravity;
using Asswipe.Shared.Events.Roll;
using Asswipe.Shared.Items;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Networking;

/// <summary>
/// Keeps this client's items where the server says (<see cref="ItemPlacementComponent"/>). The player's own moves happen here
/// first, through the ordinary hand, holster and bag systems, which know nothing of the network: this system looks at where
/// every item ended up, reports what the player moved, and puts it back if the server refuses. Items others move follow the
/// server. An enemy steered by AI moves its items on each client by itself, so those are left alone.
///
/// PostPhysics / 38: after the frame's grabs and drops, before held weapons (40), armor (41) and kits (42) are posed.
/// </summary>
public sealed class ItemSyncSystem : EntitySystem
{
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;
    [Dependency] private ClientPacketConsumerSystem _packets = default!;
    [Dependency] private NetworkPlayerSystem _player = default!;
    [Dependency] private HandsSystem _hands = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private BagGridSystem _bags = default!;
    [Dependency] private GravitySystem _gravity = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 38;

    /// <summary>How long (s) someone else's item may be elsewhere here before it is put back: their move often shows before the server's word.</summary>
    private const float Patience = 1f;
    private const double Gravity = 9.81;

    private static readonly QueryDescription Items = new QueryDescription().WithAll<ItemPlacementComponent, NetworkIdComponent, TransformComponent>();
    private static readonly QueryDescription Hands = new QueryDescription().WithAll<HandsComponent>();
    private static readonly QueryDescription Containers = new QueryDescription().WithAll<ContainerComponent>();
    private static readonly QueryDescription Holsters = new QueryDescription().WithAll<HolsterComponent>();
    private static readonly QueryDescription Bags = new QueryDescription().WithAll<InventoryGridComponent>();
    private static readonly QueryDescription Pieces = new QueryDescription().WithAll<ArmorPieceComponent>();
    private static readonly QueryDescription ActiveHands = new QueryDescription().WithAll<ActiveHandStateComponent, ActiveHandComponent>();

    private sealed class State
    {
        /// <summary>Where the item was last put, by the server or by the player.</summary>
        public ItemPlacementComponent Applied;
        /// <summary>It is there. Otherwise it still has to be put where the server has it.</summary>
        public bool Settled;
        public bool Seen;
        /// <summary>The player's newest move of it, while the server hasn't answered.</summary>
        public uint Pending;
        /// <summary>Server changes up to here are already in <see cref="Applied"/>.</summary>
        public uint Revision;
        /// <summary>The server's copy has to be at least this new before it is applied (after a refusal).</summary>
        public uint WaitFor;
        public float Astray;
    }

    private readonly Dictionary<Entity, State> _states = new();
    /// <summary>Where every item is on this client right now.</summary>
    private readonly Dictionary<Entity, ItemPlacementComponent> _local = new();
    private readonly Dictionary<Entity, TimeSpan> _attempts = new();
    private readonly List<Entity> _items = new(), _moved = new(), _apply = new();
    private uint _sequence;
    private (Entity Body, int Index) _reportedHand = (Entity.Null, -1);

    private NetworkClock Clock => Core.NetworkMessageManager.Clock;
    /// <summary>The player's body, or its ghost.</summary>
    private Entity Me => _player.LocalPlayer != Entity.Null ? _player.LocalPlayer : _me;
    private Entity _me = Entity.Null;

    public override void RegisterSystem()
    {
        Core.NetworkMessageManager.Subscribe<ItemReplyMessage>((_, reply) => OnReply(reply));
        Core.NetworkMessageManager.Subscribe<GrabContestMessage>((_, contest) => OnContest(contest));
        _packets.EntityLeaving += OnLeaving;
    }

    /// <summary>
    /// The random both this client and the server roll a pickpocketing with, or null when the server has no part in it.
    /// The attempt's time goes out with the item, if it is taken.
    /// </summary>
    public SharedRandom? PickpocketRandom(Entity thief, Entity item)
    {
        if (!_network.IsConnected || thief != Me || !_registry.TryGetNetId(item, out var itemId) || !_registry.TryGetNetId(thief, out var thiefId)) return null;
        var at = Clock.Now;
        _attempts[item] = at;
        return SharedRolls.For(Clock.RollSeed, at, thiefId.Id, itemId.Id, RollPurpose.Pickpocket);
    }

    public override void Update(float deltaTime)
    {
        if (!_network.IsConnected)
        {
            _states.Clear();
            _attempts.Clear();
            _reportedHand = (Entity.Null, -1);
            return;
        }
        _me = AdminGhostSystem.Find(Core.World);
        SyncActiveHands();
        ReportGone();
        Look();

        _moved.Clear();
        _apply.Clear();
        foreach (var item in _items) Compare(item, deltaTime);
        Report();
        Arrange();
        _attempts.Clear();

        foreach (var (item, place) in _local)
            if (place.Kind == PlacementKind.Grid) _bags.Hide(item); // also when its model loads later
    }

    // ------------------------------------------------------------------ where things are here

    private void Look()
    {
        _local.Clear();
        _items.Clear();
        void Found(Entity item, ItemPlacementComponent place)
        {
            if (SkeletonHierarchy.IsAlive(item) && item.Has<ItemPlacementComponent>()) _local.TryAdd(item, place);
        }

        Core.World.Query(in Hands, (Entity body) =>
        {
            foreach (var hand in HandsSystem.All(body))
            {
                var item = HandsSystem.Held(hand);
                int index = item == Entity.Null ? -1 : ItemPlacements.HandIndex(body, hand);
                if (index < 0) continue;
                uint held = _local.TryGetValue(item, out var other) && other.Holder == body ? other.Hands : 0;
                if (held != 0) _local.Remove(item);
                Found(item, new ItemPlacementComponent { Kind = PlacementKind.Hand, Holder = body, Hands = held | 1u << index });
            }
        });
        Core.World.Query(in Containers, (Entity holder, ref ContainerComponent container) =>
        {
            foreach (var slot in container.Slots ?? [])
                Found(slot.Item, new ItemPlacementComponent { Kind = PlacementKind.Slot, Holder = holder, Slot = slot.Name });
        });
        // A container's slots also show up as holsters of its wearer; those were found above.
        Core.World.Query(in Holsters, (Entity body, ref HolsterComponent holster) =>
        {
            foreach (var slot in holster.Slots ?? [])
                Found(slot.Storage.Item, new ItemPlacementComponent { Kind = PlacementKind.Holster, Holder = body, Slot = slot.Name });
        });
        Core.World.Query(in Bags, (Entity bag, ref InventoryGridComponent grid) =>
        {
            foreach (var entry in grid.Entries ?? [])
                Found(entry.Item, new ItemPlacementComponent { Kind = PlacementKind.Grid, Holder = bag, X = entry.X, Y = entry.Y });
        });
        Core.World.Query(in Pieces, (Entity piece, ref ArmorPieceComponent armor) =>
        {
            if (SkeletonHierarchy.IsAlive(armor.Wearer)) Found(piece, new ItemPlacementComponent { Kind = PlacementKind.Worn, Holder = armor.Wearer, Slot = armor.Socket });
        });
        Core.World.Query(in Items, (Entity item, ref TransformComponent transform) =>
        {
            _items.Add(item);
            // Something else has it (a severed hand, a circuit board): not a place the server knows.
            if (_local.ContainsKey(item) || item.Has<ParentComponent>()) return;
            _local[item] = Lying(item, transform.Position);
        });
    }

    /// <summary>The body that has what is at this place; none when it, or the bag it is in, lies on the floor.</summary>
    private Entity Carrier(ItemPlacementComponent place)
    {
        for (int depth = 0; depth < 8 && place.Kind != PlacementKind.Floor; depth++)
        {
            if (!SkeletonHierarchy.IsAlive(place.Holder)) break;
            if (!_local.TryGetValue(place.Holder, out var outer))
                return _me != Entity.Null && _me.Get<AdminGhostComponent>().Bag == place.Holder ? _me : place.Holder;
            place = outer;
        }
        return Entity.Null;
    }

    // ------------------------------------------------------------------ comparing

    private void Compare(Entity item, float deltaTime)
    {
        if (!_local.TryGetValue(item, out var local)) return;
        if (!_states.TryGetValue(item, out var state)) _states[item] = state = new State();
        var server = item.Get<ItemPlacementComponent>();

        if (state.Settled && !local.Same(state.Applied))
        {
            var (from, to) = (Carrier(state.Applied), Carrier(local));
            if (Me != Entity.Null && (from == Me || to == Me))
            {
                _moved.Add(item);
                return;
            }
            if (server.Revision <= state.Revision)
            {
                if (OwnWay(from) || OwnWay(to) || (state.Astray += deltaTime) < Patience) return;
                state.Settled = false;
            }
        }
        else state.Astray = 0f;

        if (state.Pending != 0 || state.Settled && server.Revision <= state.Revision || server.Revision < state.WaitFor) return;
        if (server.Kind != PlacementKind.Floor && !SkeletonHierarchy.IsAlive(server.Holder))
        {
            // Its holder hasn't arrived yet, or is a ghost we can't see.
            Detach(item);
            state.Settled = false;
            state.Seen = true;
            if (!item.Has<CarriedUnseenComponent>()) AddComponent(item, new CarriedUnseenComponent());
            return;
        }
        _apply.Add(item);
    }

    /// <summary>Moves its items without the server: an AI's body, or something only this client has.</summary>
    private static bool OwnWay(Entity body) => body != Entity.Null && (body.Has<AiComponent>() || !body.Has<NetworkIdComponent>());

    // ------------------------------------------------------------------ the player's moves

    private uint IdOf(Entity e) => _registry.TryGetNetId(e, out var id) ? id.Id : 0u;
    private Entity Find(uint id) => _registry.TryGetEntity(new NetEntity(id), out var e) && e.IsAlive() ? e : Entity.Null;

    private void Send<T>(T message) where T : struct, INetworkMessage
    {
        if (_network.Connection.ServerPeer is { } server) Core.NetworkMessageManager.SendMessage(server, message, DeliveryMethod.ReliableOrdered);
    }

    private void Report()
    {
        // What leaves the hands goes first: the server checks one move at a time, and the next one may need them.
        foreach (var item in _moved.OrderBy(item => _states[item].Applied.Kind == PlacementKind.Hand && _local[item].Kind != PlacementKind.Hand ? 0 : 1))
        {
            var state = _states[item];
            var to = _local[item];
            if (to.Kind != PlacementKind.Floor && IdOf(to.Holder) == 0) continue;
            var drawn = to.Kind is PlacementKind.Slot or PlacementKind.Holster
                ? _moved.FirstOrDefault(other => other != item && _states[other].Applied.Same(to), Entity.Null) : Entity.Null;
            state.Pending = ++_sequence;
            Send(new ItemActionMessage
            {
                Sequence = state.Pending, Item = IdOf(item), From = IdOf(Carrier(state.Applied)),
                At = _attempts.TryGetValue(item, out var at) ? at : Clock.Now,
                Kind = to.Kind, Holder = IdOf(to.Holder), Slot = to.Slot, Hands = to.Hands, X = to.X, Y = to.Y,
                Position = to.Position, Rest = to.Rest, Up = to.Up,
                Drawn = IdOf(drawn)
            });
        }
        foreach (var item in _moved)
            if (_states[item] is { Pending: not 0 } state) state.Applied = _local[item];
    }

    /// <summary>Items the player used up (threw) are gone here already.</summary>
    private void ReportGone()
    {
        foreach (var (item, state) in _states.Where(s => !s.Key.IsAlive()).ToList())
        {
            _states.Remove(item);
            if (Me == Entity.Null || state.Applied.Kind != PlacementKind.Hand || state.Applied.Holder != Me || IdOf(item) == 0) continue;
            Send(new ItemActionMessage { Sequence = ++_sequence, Item = IdOf(item), From = IdOf(Me), At = Clock.Now, Kind = PlacementKind.Gone });
        }
    }

    private void OnReply(ItemReplyMessage reply)
    {
        if (!reply.Accepted) LogInfo($"Item {reply.Item}: {reply.Reason}");
        // An older move's answer doesn't matter: the newest one's says where the item is.
        if (!_states.TryGetValue(Find(reply.Item), out var state) || state.Pending != reply.Sequence) return;
        state.Pending = 0;
        if (reply.Accepted) state.Revision = reply.Revision;
        else
        {
            state.Settled = false;
            state.WaitFor = reply.Revision;
        }
    }

    private void OnContest(GrabContestMessage contest)
    {
        var shown = new ContestRollEvent
        {
            Kind = ContestKind.Attribute, First = Find(contest.First), Second = Find(contest.Second),
            FirstValue = contest.FirstRoll, SecondValue = contest.SecondRoll
        };
        if (shown.First != Entity.Null && shown.Second != Entity.Null) EventBus.Send(ref shown);
    }

    // ------------------------------------------------------------------ the server's moves

    private void Arrange()
    {
        // Everything comes off before anything goes on, so items can trade places. Worn pieces go on before what they hold.
        foreach (var item in _apply)
            if (!_local[item].Same(item.Get<ItemPlacementComponent>())) Detach(item);
        foreach (var item in _apply.OrderBy(item => item.Get<ItemPlacementComponent>().Kind == PlacementKind.Worn ? 0 : 1))
        {
            var state = _states[item];
            var to = item.Get<ItemPlacementComponent>();
            bool there = to.Kind == PlacementKind.Floor
                ? !state.Seen || PutDown(item, to, fall: to.Revision > state.Revision)
                : _local[item].Same(to) || Attach(item, to);
            state.Seen = true;
            state.Settled = there;
            if (!there) continue; // its body is still loading: again next frame
            if (item.Has<CarriedUnseenComponent>()) RemoveComponent<CarriedUnseenComponent>(item);
            state.Applied = to;
            state.Revision = to.Revision;
            state.WaitFor = 0;
            state.Astray = 0f;
            _local[item] = to;
        }
    }

    private void Detach(Entity item)
    {
        var place = _local[item];
        var holder = place.Holder;
        switch (place.Kind)
        {
            case PlacementKind.Hand:
                _hands.LetGo(holder, item);
                break;
            case PlacementKind.Slot:
                foreach (var slot in holder.Get<ContainerComponent>().Slots)
                    if (slot.Item == item) slot.Item = Entity.Null;
                if (Wearer(holder) is var body && body != Entity.Null) _inventory.ForgetAttachment(body, item);
                break;
            case PlacementKind.Holster:
                foreach (var slot in holder.Get<HolsterComponent>().Slots)
                    if (slot.Storage.Item == item) slot.Storage.Item = Entity.Null;
                break;
            case PlacementKind.Grid:
                holder.Get<InventoryGridComponent>().Remove(item);
                _bags.Show(item);
                break;
            case PlacementKind.Worn:
                _inventory.RemoveWear(holder, item);
                break;
        }
        if (item.Has<FloorItemComponent>()) RemoveComponent<FloorItemComponent>(item);
        var at = item.Get<TransformComponent>().Position;
        _local[item] = ItemPlacementComponent.OnFloor(at, new Landing(at, _gravity.UpAt(at)));
    }

    private ItemPlacementComponent Lying(Entity item, Vector3D<double> at) =>
        ItemPlacementComponent.OnFloor(at, item.Has<FloorItemComponent>() && item.Get<FloorItemComponent>().To is var to && to.Up != default && to.Above(at) > 0.0 ? to : new Landing(at, _gravity.UpAt(at)));

    private bool PutDown(Entity item, ItemPlacementComponent to, bool fall)
    {
        ref var transform = ref item.Get<TransformComponent>();
        transform.Position = fall ? to.Position : to.Rest;
        transform.WorldMatrix = transform.LocalMatrix;
        if (fall && to.Rise > 0f) AddComponent(item, FloorItemComponent.Tossed(to.Position, to.Landing, to.Rise, Gravity, _gravity.At(to.Position).Length()));
        else AddComponent(item, new FloorItemComponent { Falling = fall && to.Landing.Above(to.Position) > 0.0, To = to.Landing, Gravity = Gravity });
        return true;
    }

    private static Entity Wearer(Entity piece) =>
        piece.Has<ArmorPieceComponent>() && SkeletonHierarchy.IsAlive(piece.Get<ArmorPieceComponent>().Wearer) ? piece.Get<ArmorPieceComponent>().Wearer : Entity.Null;

    private bool Attach(Entity item, ItemPlacementComponent to)
    {
        var holder = to.Holder;
        switch (to.Kind)
        {
            case PlacementKind.Hand:
                var grips = HandsSystem.All(holder)
                    .Where(hand => HandsSystem.Valid(hand) && ItemPlacements.HandIndex(holder, hand) is >= 0 and var index && (to.Hands >> index & 1) != 0)
                    .OrderByDescending(hand => hand == HandsSystem.Active(holder)).ToArray();
                foreach (var hand in grips) Evict(HandsSystem.Held(hand));
                return _hands.Grip(holder, item, grips);
            case PlacementKind.Slot:
                if (!holder.Has<ContainerComponent>()) return false;
                if (Wearer(holder) is var body && body != Entity.Null) return _inventory.StoreInSlot(body, holder, to.Slot, item);
                return Store(holder.Get<ContainerComponent>().Slots.FirstOrDefault(slot => slot.Name == to.Slot), item);
            case PlacementKind.Holster:
                return holder.Has<HolsterComponent>() &&
                    Store(holder.Get<HolsterComponent>().Slots.FirstOrDefault(slot => slot.Name == to.Slot)?.Storage, item);
            case PlacementKind.Grid:
                var size = ItemPlacements.Size(item);
                if (!holder.Has<InventoryGridComponent>() || !holder.Get<InventoryGridComponent>().Insert(item, to.X, to.Y, size.CellsWide, size.CellsHigh)) return false;
                _bags.Hide(item);
                return true;
            case PlacementKind.Worn:
                return item.Has<ArmorPieceComponent>() && _inventory.WearPiece(holder, item, to.Slot);
            default:
                return false;
        }
    }

    private static bool Store(ContainerSlot? slot, Entity item)
    {
        if (slot == null || SkeletonHierarchy.IsAlive(slot.Item)) return false;
        slot.Item = item;
        return true;
    }

    /// <summary>Something only this client has in a hand the server filled: it goes back to where the server has it.</summary>
    private void Evict(Entity item)
    {
        if (item == Entity.Null || !_states.TryGetValue(item, out var state) || state.Pending != 0 || !_local.ContainsKey(item)) return;
        Detach(item);
        state.Settled = false;
    }

    /// <summary>
    /// A body is about to go: what it held must not go with its hands, since the server dropped it, or the body only went out
    /// of our sight. An item that goes leaves its slot or cell free.
    /// </summary>
    private void OnLeaving(Entity entity)
    {
        if (!entity.Has<HandsComponent>() && !entity.Has<ItemPlacementComponent>()) return;
        Look();
        if (_local.ContainsKey(entity)) Detach(entity);
        foreach (var item in _items)
            if (_local.TryGetValue(item, out var place) && place.Kind == PlacementKind.Hand && place.Holder == entity)
            {
                Detach(item);
                if (_states.TryGetValue(item, out var state)) state.Settled = false;
            }
    }

    // ------------------------------------------------------------------ active hands

    private void SyncActiveHands()
    {
        var me = Me;
        if (me != Entity.Null && HandsSystem.Active(me) is var active && active != Entity.Null)
        {
            var hand = (me, ItemPlacements.HandIndex(me, active));
            if (hand.Item2 >= 0 && hand != _reportedHand)
            {
                _reportedHand = hand;
                Send(new ActiveHandMessage { Index = (byte)hand.Item2 });
            }
        }
        Core.World.Query(in ActiveHands, (Entity body, ref ActiveHandStateComponent state, ref ActiveHandComponent current) =>
        {
            if (body == me) return;
            foreach (var hand in HandsSystem.All(body))
                if (HandsSystem.Valid(hand) && ItemPlacements.HandIndex(body, hand) == state.Index) current.Hand = hand;
        });
    }
}
