using Asswipe.Shared.Components.Cars;
﻿using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Planet;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Systems.Space;
using Asswipe.Shared.Systems.Wormholes;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Data.Sight;
using Asswipe.Shared.Network;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Sight;
using Silk.NET.Maths;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Server.Systems;

public sealed class ServerPvsSystem : EntitySystem
{
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private NetworkDirtyManager _dirty = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private WormholeSystem _wormholes = default!;
    [Dependency] private ShipSystem _ships = default!;

    // Arch: Use QueryDescription instead of QueryBuilder
    private readonly QueryDescription _pvsQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, NetworkIdComponent, ReplicatedTag>();

    /// <summary>Bags in bags in hands: where an item is, is where the last one is.</summary>
    private const int MostHolders = 8;

    private SightGrid<(Entity Entity, uint Id)>? _grid;
    private readonly NetDataWriter _writer = new();
    private NetworkEntityReferences _references = null!;
    private static readonly HashSet<Type> Replicated = EntityComponentHelper.GetReplicatedComponentTypes().ToHashSet();

    // Map to your Core execution phase (PrePhysics)
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem()
    {
        // Arch queries are declarative and evaluated dynamically via world.Query
        _references = new NetworkEntityReferences(Core.NetworkEntityRegistry);
    }

    public override void Update(float deltaTime)
    {
        // Shots and characters ray cast against the map all through the tick.
        if ((Core.WorldQuery is ShipWorldQuery ships ? ships.Inner : Core.WorldQuery) is MapCollisionQuery map)
        {
            map.Remembers = true;
            map.Look();
        }
        if (_net.ActiveSessions.Any()) FillGrid();
        foreach (var session in _net.ActiveSessions)
        {
            var camEnt = GetEntity(session.CameraEntity);
            // A ghost's last body may be gone; the ghost itself is only on its client, and must keep getting the world.
            var camPos = camEnt.IsAlive() ? camEnt.Get<TransformComponent>().Position : Vector3D<double>.Zero;

            HashSet<uint> currentTickVisible = new();
            List<Entity> enteringEntities = new();
            List<Entity> updatingEntities = new();
            List<Entity> stayingEntities = new();
            bool seesGhosts = GhostSight.Sees(session);

            // 1. What is near enough to one of this session's eyes
            int slot = 0;
            var eyeSlot = _spaces.SlotAt(camPos);
            void See((Entity, uint) near)
            {
                var (e, id) = near;
                if (_spaces.Map.Several && !e.Has<SpaceComponent>() && _spaces.SlotOf(e) != slot && !Carried(e)) return;
                // Space settings normally replicate everywhere. A moving car and its
                // children must instead enter and leave together with the nearby hull.
                var vehicle = e.Has<CarComponent>() ? e : _spaces.EntityOf(_spaces.SlotOf(e));
                if (vehicle != Entity.Null && vehicle.Has<CarComponent>() && vehicle.Has<ShipComponent>() &&
                    _ships.DistanceSquared(eyeSlot, camPos, vehicle.Get<SpaceComponent>().Slot, vehicle.Get<ShipComponent>())
                        > ShipSystem.SimulationRange * ShipSystem.SimulationRange) return;
                if (!GhostSight.Visible(e, session.GhostEntity, seesGhosts)) return;

                if (!currentTickVisible.Add(id)) return; // another eye saw it already

                if (!session.VisibleEntities.Contains(id))
                {
                    // ENTERED VIEW: Needs a full spawn packet with all components
                    enteringEntities.Add(e);
                }
                else
                {
                    stayingEntities.Add(e);
                    // STAYED IN VIEW: Check if any component on this entity was marked dirty this tick
                    if (HasAnyDirtyComponent(e))
                    {
                        updatingEntities.Add(e);
                    }
                }
            }
            // From a place, and from the same place in every ship or car around it.
            void SeeWithShips(Vector3D<double> place, Action<Vector3D<double>> look)
            {
                int around = slot = _spaces.SlotAt(place);
                look(place);
                if (!_ships.Slots.Any()) return;
                foreach (int other in _spaces.Map.Open)
                {
                    if (other == around || !_ships.Between(around, other, out var into)) continue;
                    slot = other;
                    look(into.Of(place));
                }
            }
            slot = _spaces.SlotAt(camPos);
            _grid!.Around(camPos, See);
            // Aboard a ship and outside it, one sees the other.
            if (_ships.Slots.Any())
            {
                int own = slot;
                foreach (int other in _spaces.Map.Open)
                {
                    if (other == own || !_ships.Between(own, other, out var pose)) continue;
                    slot = other;
                    _grid.Around(pose.Of(camPos), See);
                }
                slot = own;
            }
            // A mouth nearby is an eye at its other end, which sees less far the further away the mouth is.
            var throat = _wormholes.ThroatAround(camPos, out _);
            foreach (var hole in _wormholes.Open)
            {
                // From inside a throat both ends are seen.
                bool inside = throat is { } own && (own == hole || own == hole.Back);
                // Aboard something, the mouths outside count too.
                var way = inside ? null : _wormholes.PoseTo(camPos, hole.Near.Center);
                if (!inside && way == null) continue;
                double before = way is not { } pose ? 0.0 : Math.Max(0.0, (pose.Of(camPos) - hole.Near.Center).Length - hole.Radius);
                double people = hole.Reach(_wormholes.Rules.PeopleReach, before);
                if (people <= 0.0) continue;
                int here = slot;
                double items = hole.Radius + hole.Reach(_wormholes.Rules.ItemReach, before);
                var far = hole.Far.Center;
                SeeWithShips(far, at => _grid.Around(at, items, hole.Radius + people, See));
                if (hole.HasThroat && !inside) SeeWithShips(hole.Throat, at => _grid.Around(at, See));
                slot = here;
            }

            // 2. Determine entities that LEFT view
            List<uint> leavingEntities = new();
            foreach (var oldId in session.VisibleEntities)
            {
                if (!currentTickVisible.Contains(oldId))
                {
                    leavingEntities.Add(oldId);
                }
            }

            // --- SEND PACKETS ---

            // A. Entering View (Full Entity Spawn + All Components)
            if (enteringEntities.Count > 0)
            {
                _writer.Reset();
                _writer.Put((byte)PacketType.EntitySpawnSync);
                _writer.Put((ushort)enteringEntities.Count);

                // Every id first, so the entities can refer to each other whatever their order.
                foreach (var entity in enteringEntities) _writer.Put(entity.Get<NetworkIdComponent>().NetId.Id);
                foreach (var entity in enteringEntities) SerializeAllComponents(entity, _writer);

                session.Peer.Send(_writer, channelNumber: 0, DeliveryMethod.ReliableOrdered);
            }

            SendReliableChanges(session, stayingEntities, enteringEntities);

            // B. Stayed in View & Modified (Incremental Component Updates). Unreliable packets can't be fragmented by
            //    LiteNetLib, so split the update into as many packets as it takes to stay under the MTU.
            if (updatingEntities.Count > 0)
                SendWorldState(session, updatingEntities);

            // C. Left View (Despawn)
            if (leavingEntities.Count > 0)
            {
                _writer.Reset();
                _writer.Put((byte)PacketType.EntityDespawnSync);
                _writer.Put((ushort)leavingEntities.Count);

                foreach (var id in leavingEntities)
                {
                    _writer.Put(id);
                }

                session.Peer.Send(_writer, channelNumber: 0, DeliveryMethod.ReliableOrdered);
            }

            // Update session tracking cache
            session.VisibleEntities.Clear();
            foreach (var id in currentTickVisible)
            {
                session.VisibleEntities.Add(id);
            }
        }

        // Clear dirty manager state at the end of the tick after all sessions have synced
        _dirty.ClearAll();
    }

    /// <summary>What someone holds is where they are, whatever its own place says.</summary>
    private static bool Carried(Entity e) => e.Has<ItemPlacementComponent>() && e.Get<ItemPlacementComponent>().Kind != PlacementKind.Floor;

    private void FillGrid()
    {
        if (_grid == null)
        {
            var rules = Proto.TryIndex<SightRulesPrototype>(SightRulesPrototype.DefaultId) ?? new SightRulesPrototype();
            _grid = new((rules.SmallCell, rules.SmallRange), (rules.LargeCell, rules.LargeRange));
        }
        _grid.Clear();
        Core.World.Query(in _pvsQueryDesc, (Entity e, ref TransformComponent transform, ref NetworkIdComponent netId) =>
        {
            // What someone carries is seen as far as they are.
            var holder = e;
            for (int i = 0; i < MostHolders && holder.Has<ItemPlacementComponent>() && holder.Get<ItemPlacementComponent>() is { Kind: not PlacementKind.Floor } place
                            && place.Holder != Entity.Null && place.Holder.IsAlive() && place.Holder.Has<TransformComponent>(); i++) holder = place.Holder;
            var level = holder.Has<PlanetComponent>() || holder.Has<SpaceComponent>() || holder.Has<LevelStampComponent>() || holder.Has<SolarBodyComponent>() ? SightLevel.Everywhere : holder.Has<ItemComponent>() ? SightLevel.Small : SightLevel.Large;
            _grid.Add(level, holder == e ? transform.Position : holder.Get<TransformComponent>().Position, (e, netId.NetId.Id));
        });
    }

    private readonly NetDataWriter _entityWriter = new();

    /// <summary>Changes that happen once: components taken off, and ones marked with DirtyReliable (or just added). Items whose
    /// holder just came into view have their place sent again, since the client had no one to give them to.</summary>
    private void SendReliableChanges(ClientSession session, List<Entity> entities, List<Entity> entering)
    {
        var holders = entering.ToHashSet();
        bool Rejoined(Entity e) => holders.Count > 0 && e.Has<ItemPlacementComponent>() && holders.Contains(e.Get<ItemPlacementComponent>().Holder);

        var removed = entities.Where(e => _dirty.RemovedOf(e).Any(Replicated.Contains)).ToList();
        if (removed.Count > 0)
        {
            _writer.Reset();
            _writer.Put((byte)PacketType.ComponentRemoveSync);
            _writer.Put((ushort)removed.Count);
            foreach (var entity in removed)
            {
                var types = _dirty.RemovedOf(entity).Where(Replicated.Contains).ToList();
                _writer.Put(entity.Get<NetworkIdComponent>().NetId.Id);
                _writer.Put((ushort)types.Count);
                foreach (var type in types) _writer.Put(type.FullName ?? string.Empty);
            }
            session.Peer.Send(_writer, channelNumber: 0, DeliveryMethod.ReliableOrdered);
        }

        var changed = entities.Where(e => _dirty.ReliableOf(e).Any(Replicated.Contains) || Rejoined(e)).ToList();
        if (changed.Count == 0) return;
        _writer.Reset();
        _writer.Put((byte)PacketType.WorldStateSync);
        _writer.Put((ushort)changed.Count);
        foreach (var entity in changed)
        {
            _writer.Put(entity.Get<NetworkIdComponent>().NetId.Id);
            var types = (Rejoined(entity) ? _dirty.ReliableOf(entity).Union([typeof(ItemPlacementComponent)]) : _dirty.ReliableOf(entity)).Where(t => Replicated.Contains(t) && EntityComponentHelper.HasComponentDynamic(entity, t)).ToList();
            _writer.Put((ushort)types.Count);
            foreach (var type in types)
            {
                _writer.Put(type.FullName ?? string.Empty);
                EntityComponentHelper.SerializeComponentDynamic(entity, type, _writer, _references);
            }
        }
        session.Peer.Send(_writer, channelNumber: 0, DeliveryMethod.ReliableOrdered);
    }

    private void SendWorldState(ClientSession session, List<Entity> entities)
    {
        int max = session.Peer.GetMaxSinglePacketSize(DeliveryMethod.Unreliable);
        const int header = 1 + sizeof(ushort);
        int countPos = 0;
        ushort count = 0;

        void Begin()
        {
            _writer.Reset();
            _writer.Put((byte)PacketType.WorldStateSync);
            countPos = _writer.Length;
            _writer.Put((ushort)0);
            count = 0;
        }

        void Flush()
        {
            if (count == 0) return;
            // Patch the entity count written as a placeholder in Begin().
            _writer.Data[countPos] = (byte)count;
            _writer.Data[countPos + 1] = (byte)(count >> 8);
            session.Peer.Send(_writer, channelNumber: 0, DeliveryMethod.Unreliable);
        }

        Begin();
        foreach (var entity in entities)
        {
            _entityWriter.Reset();
            _entityWriter.Put(entity.Get<NetworkIdComponent>().NetId.Id);
            SerializeDirtyComponents(entity, _entityWriter);

            // A single entity that can't fit an unreliable packet on its own goes reliably (LiteNetLib fragments those).
            if (_entityWriter.Length + header > max)
            {
                var big = new NetDataWriter();
                big.Put((byte)PacketType.WorldStateSync);
                big.Put((ushort)1);
                big.Put(_entityWriter.Data, 0, _entityWriter.Length);
                session.Peer.Send(big, channelNumber: 0, DeliveryMethod.ReliableOrdered);
                continue;
            }

            if (_writer.Length + _entityWriter.Length > max)
            {
                Flush();
                Begin();
            }
            _writer.Put(_entityWriter.Data, 0, _entityWriter.Length);
            count++;
        }
        Flush();
    }

    private bool HasAnyDirtyComponent(Entity entity)
    {
        foreach (var compType in EntityComponentHelper.GetReplicatedComponentTypes())
        {
            if (_dirty.IsDirty(entity, compType))
                return true;
        }
        return false;
    }

    private void SerializeAllComponents(Entity entity, NetDataWriter writer)
    {
        var componentTypes = EntityComponentHelper.GetReplicatedComponentTypes();

        ushort activeComponentCount = 0;
        foreach (var compType in componentTypes)
        {
            if (EntityComponentHelper.HasComponentDynamic(entity, compType))
            {
                activeComponentCount++;
            }
        }

        writer.Put(activeComponentCount);

        foreach (var compType in componentTypes)
        {
            if (EntityComponentHelper.HasComponentDynamic(entity, compType))
            {
                writer.Put(compType.FullName ?? string.Empty);
                EntityComponentHelper.SerializeComponentDynamic(entity, compType, writer, _references);
            }
        }
    }

    private void SerializeDirtyComponents(Entity entity, NetDataWriter writer)
    {
        var componentTypes = EntityComponentHelper.GetReplicatedComponentTypes();

        ushort activeComponentCount = 0;
        foreach (var compType in componentTypes)
        {
            if (_dirty.IsDirty(entity, compType) && EntityComponentHelper.HasComponentDynamic(entity, compType))
            {
                activeComponentCount++;
            }
        }


        writer.Put(activeComponentCount);

        foreach (var compType in componentTypes)
        {
            if (_dirty.IsDirty(entity, compType) && EntityComponentHelper.HasComponentDynamic(entity, compType))
            {
                writer.Put(compType.FullName ?? string.Empty);
                EntityComponentHelper.SerializeComponentDynamic(entity, compType, writer, _references);
            }
        }
    }
}