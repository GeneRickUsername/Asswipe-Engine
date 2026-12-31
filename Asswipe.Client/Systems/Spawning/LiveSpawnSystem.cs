using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Services;
using Asswipe.Client.Systems.Admin;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes.Maps;
using Asswipe.Shared.Systems.Maps;
using Asswipe.Shared.Systems.Space;
using LiteNetLib;

namespace Asswipe.Client.Systems.Spawning;

/// <summary>Puts things into the running game. They last until the map is loaded again. On a server the server is asked to.</summary>
public sealed class LiveSpawnSystem : EntitySystem, ISpawnTarget
{
    [Dependency] private ClientNetworkManager _network = default!;
    [Dependency] private SinglePlayerSystem _game = default!;
    [Dependency] private LevelStampSystem _stamps = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private SpawnPlacementSystem _placement = default!;
    [Dependency] private MapSystem _maps = default!;

    private static readonly QueryDescription Players = new QueryDescription().WithAll<CombatMovementComponent, TransformComponent>();

    /// <summary>What the server last answered, until someone reads it.</summary>
    public string? Answer;

    public override void RegisterSystem() => Core.NetworkMessageManager.Subscribe<StampAnswerMessage>((_, m) =>
    {
        Answer = m.Text;
        if (!m.Done) LogWarning(m.Text);
    });

    public Entity Player
    {
        get
        {
            var player = Entity.Null;
            Core.World.Query(in Players, (Entity e, ref CombatMovementComponent move) => { if (move.PlayerControlled) player = e; });
            return player;
        }
    }

    public double Floor
    {
        get
        {
            if (Player is var player && player != Entity.Null) return player.Get<TransformComponent>().Position.Y;
            if (AdminGhostSystem.FindGhost(Core.World) is var ghost && ghost != Entity.Null && ghost.Has<TransformComponent>())
                return ghost.Get<TransformComponent>().Position.Y - 1.5;
            return 0.0;
        }
    }

    public bool Put(string prototype, in SpawnSpot spot, out string said)
    {
        said = $"Put down '{prototype}'.";
        if (_network.IsConnected)
            return Send(new AdminSpawnMessage { Prototype = prototype, X = (float)spot.At.X, Y = (float)spot.At.Y, Z = (float)spot.At.Z }, out said);
        if (Make(prototype, spot) != Entity.Null) return true;
        said = $"'{prototype}' can't be spawned.";
        return false;
    }

    /// <summary>Spawns something here as a part of the current map, so it goes when the map does. Null when it can't be made.</summary>
    public Entity Make(string prototype, in SpawnSpot spot)
    {
        if (Proto.TryGetEntityPrototype(prototype)?.Components.ContainsKey("CombatMovement") == true) return _maps.SpawnCharacter(prototype, spot.At, 0f, playerControlled: false);
        var overrides = new Dictionary<string, object> { ["position"] = new List<object> { spot.At.X, spot.At.Y, spot.At.Z } };
        var entity = Core.SpawnFromPrototype(prototype, new Dictionary<Type, Dictionary<string, object>> { [typeof(TransformComponent)] = overrides });
        if (entity == Entity.Null || !entity.IsAlive()) return Entity.Null;
        _placement.Place(entity, spot.At, spot.Turn);
        _maps.Adopt(entity);
        return entity;
    }

    public bool Put(SpawnPartPrototype part, in SpawnSpot spot, out string said) => Put(part.Entity, spot.For(part, MapMath.Euler(part.Turn)), out said);

    public bool Stamp(in LevelStampComponent what, in TransformComponent at, Entity replaced, out string said)
    {
        said = $"Stamped '{what.Level}'.";
        if (_network.IsConnected)
            return Send(new StampRequestMessage { Request = StampRequest.Make, Stamp = IdOf(replaced), What = what, At = at.Position, Turn = at.Rotation }, out said);
        bool done = _stamps.Replace(replaced, what, at, mapInit: true, out string error);
        if (!done) said = error;
        return done;
    }

    public bool Remove(Entity stamp, out string said)
    {
        said = "It is gone.";
        if (_network.IsConnected) return Send(new StampRequestMessage { Request = StampRequest.Remove, Stamp = IdOf(stamp) }, out said);
        bool done = _stamps.Remove(stamp, out string error);
        if (!done) said = error;
        return done;
    }

    public bool Go(Entity stamp, out string said)
    {
        if (_network.IsConnected) return Send(new StampRequestMessage { Request = StampRequest.Go, Stamp = IdOf(stamp) }, out said);
        if (!_stamps.TryEntrance(stamp, out var to, out said)) return false;
        said = $"Went to '{stamp.Get<LevelStampComponent>().Level}'.";
        var ghost = AdminGhostSystem.FindGhost(Core.World);
        if (ghost != Entity.Null) { _maps.Place(ghost, to, ghost.Get<TransformComponent>().Rotation); return true; }
        if (_game.PlayerEntity is var player && (player == Entity.Null || !player.IsAlive())) { said = "You have no body to send there."; return false; }
        _spaces.Cross(player, to, Quaternion.Identity);
        return true;
    }

    private static uint IdOf(Entity e) => e != Entity.Null && e.IsAlive() && e.Has<NetworkIdComponent>() ? e.Get<NetworkIdComponent>().NetId.Id : 0;

    private bool Send<T>(T message, out string said) where T : struct, INetworkMessage
    {
        said = "Not connected.";
        if (_network.Connection.ServerPeer is not { } peer) return false;
        Core.NetworkMessageManager.SendMessage(peer, message, DeliveryMethod.ReliableOrdered);
        said = "Asked the server.";
        return true;
    }
}
