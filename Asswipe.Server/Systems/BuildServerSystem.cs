using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Building;
using Asswipe.Shared.Items;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Systems.Building;
using Asswipe.Shared.Systems.Economy;
using Asswipe.Shared.Systems.Gravity;
using LiteNetLib;
using Silk.NET.Maths;

namespace Asswipe.Server.Systems;

/// <summary>Players' building: checks that what they build with is in their hand and the place in reach, and does it.</summary>
public sealed class BuildServerSystem : EntitySystem
{
    [Dependency] private ServerEntityManager _entities = default!;
    [Dependency] private ServerNetworkManager _net = default!;
    [Dependency] private NetworkEntityRegistry _registry = default!;
    [Dependency] private BuildingSystem _building = default!;
    [Dependency] private BuildStockSystem _stock = default!;
    [Dependency] private CoinStackSystem _coins = default!;
    [Dependency] private GravitySystem _gravity = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 105;

    /// <summary>Seconds of work a player can have saved up, so that late messages still count in full.</summary>
    private const float MostSaved = 0.5f;
    /// <summary>How far (m) above and below the point someone names there has to be ground, and how far things made in the air fall.</summary>
    private const float GroundSlack = 0.3f;

    private readonly Dictionary<ClientSession, float> _saved = new();

    public override void RegisterSystem()
    {
        Core.NetworkMessageManager.Subscribe<BuildWorkMessage>(OnWork);
        Core.NetworkMessageManager.Subscribe<StackMergeMessage>(OnMerge);
    }

    public override void Update(float deltaTime)
    {
        foreach (var session in _net.ActiveSessions) _saved[session] = MathF.Min(_saved.GetValueOrDefault(session, MostSaved) + deltaTime, MostSaved);
        foreach (var session in _saved.Keys.ToList())
            if (!_net.ActiveSessions.Contains(session)) _saved.Remove(session);
    }

    private Entity Find(uint id) => id != 0 && _registry.TryGetEntity(new NetEntity(id), out var e) && e.IsAlive() ? e : Entity.Null;

    /// <summary>The sender, if they can act and that is what they have in their active hand (0: nothing).</summary>
    private bool Holds(NetPeer? peer, uint heldId, out ClientSession session, out Entity actor, out Entity held)
    {
        session = _net.ActiveSessions.FirstOrDefault(s => s.Peer == peer)!;
        actor = session?.PlayerEntity ?? Entity.Null;
        held = Find(heldId);
        if (!SkeletonHierarchy.IsAlive(actor) || !actor.Has<TransformComponent>() || !ActRules.CanAct(actor)) return false;
        uint active = 1u << ItemPlacements.ActiveHand(actor);
        if (heldId != 0) return InHand(actor, held) is { } hands && (hands & active) != 0;
        return !ItemPlacements.In(Core.World, actor).Any(i => (InHand(i, i) ?? 0u) is var hands && (hands & active) != 0);
    }

    /// <summary>The hands an item is in, or null when it is in none of this actor's.</summary>
    private static uint? InHand(Entity actor, Entity item) =>
        item != Entity.Null && item.Has<ItemPlacementComponent>() && item.Get<ItemPlacementComponent>() is { Kind: PlacementKind.Hand } at && (actor == item || at.Holder == actor)
            ? at.Hands : null;

    private void OnWork(NetPeer? peer, BuildWorkMessage message)
    {
        if (!Holds(peer, message.Held, out var session, out var actor, out var held) || message.Side >= BlockSides.Count || message.Edge >= BlockSides.Count) return;
        Entity grid = Find(message.Grid), item = Find(message.Item);
        // Something that has gone in the meantime isn't bare ground.
        if (message.Grid != 0 && (grid == Entity.Null || !grid.Has<BlockGridComponent>() || !grid.Has<TransformComponent>()) || message.Item != 0 && item == Entity.Null) return;
        if (item != Entity.Null && !_stock.Loose(item)) return;
        var place = new BuildPlace(grid, grid == Entity.Null ? default : message.Cell, grid == Entity.Null ? BlockSide.Down : (BlockSide)message.Side, item, message.Point, message.Yaw, (BlockSide)message.Edge);
        if (grid != Entity.Null && (BlockSeams.All(place.Side) & place.Edge.Bit()) == 0) return;
        var shoulders = BuildingSystem.Shoulders(actor, _building.Rules);
        // Written so that numbers that aren't numbers fail too.
        if (!((BuildingSystem.PointOf(place) - shoulders).Length <= _building.Rules.Reach + ItemPlacements.ReachSlack + (grid == Entity.Null ? 0f : HalfDiagonal))) return;
        if (place.OnGround && !(float.IsFinite(message.Yaw) && _building.Alone(message.Point) && Ground(message.Point + Vector3D<double>.UnitY * GroundSlack, GroundSlack * 2f) != null)) return;
        float seconds = MathF.Min(_saved.GetValueOrDefault(session), message.Seconds);
        if (!(seconds > 0f)) return;
        _saved[session] -= seconds;
        _building.Work(actor, held, place, message.Turn, seconds);
    }

    /// <summary>From the middle of a side to its corner: the cursor was somewhere on the side.</summary>
    private const float HalfDiagonal = 0.71f;

    private void OnMerge(NetPeer? peer, StackMergeMessage message)
    {
        if (!Holds(peer, message.Held, out _, out var actor, out var held) || held == Entity.Null || Find(message.Into) is var into && !_stock.Loose(into)) return;
        double distance = (into.Get<TransformComponent>().Position - BuildingSystem.Shoulders(actor, _building.Rules)).Length;
        if (distance <= _building.Rules.Reach + ItemPlacements.ReachSlack && !_stock.Merge(actor, held, into)) _coins.Merge(actor, held, into);
    }

    /// <summary>Only the builder is told how it went.</summary>
    [Event]
    public void OnDone(Entity<TransformComponent> actor, ref BuildStepDoneEvent ev)
    {
        if (ev.Undo || !Core.IsServer || _net.ActiveSessions.FirstOrDefault(s => s.PlayerEntity == actor.Owner) is not { } session) return;
        Core.NetworkMessageManager.SendMessage(session.Peer, new BuildResultMessage { Ruined = ev.Quality == null, Quality = (sbyte)(ev.Quality ?? 0) }, DeliveryMethod.ReliableOrdered);
    }

    private double? Ground(Vector3D<double> from, float down) =>
        Core.WorldQuery is { } world && world.RaycastWorld(from, -Vector3.UnitY, down, out var hit) ? from.Y - hit.Distance : null;

    [Event]
    public void OnMade(ref BuildMadeEvent ev)
    {
        if (!Core.IsServer) return;
        if (!ev.Grid)
        {
            // Here it has landed already; it falls where people see it.
            var at = ev.Made.Get<TransformComponent>().Position;
            var to = _gravity.Land(at);
            if (ev.Made.Has<ItemComponent>()) AddComponent(ev.Made, ItemPlacementComponent.OnFloor(at, to) with { Revision = 1 });
            ev.Made.Get<TransformComponent>().Position = to.Rest;
        }
        _entities.RegisterReplicated(ev.Made);
    }
}
