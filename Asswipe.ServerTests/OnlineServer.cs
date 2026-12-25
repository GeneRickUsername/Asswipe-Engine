using System.Diagnostics;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Server;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Items;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Accounts;
using Asswipe.Shared.Network.Messages;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.ServerTests;

/// <summary>A running server with one player on it, who came in over the network and only knows what was sent.</summary>
public sealed class OnlineServer : IDisposable
{
    private readonly GameServer _server;
    private readonly NetManager _client;
    private readonly NetworkMessageManager _messages = new();
    private readonly Dictionary<uint, Dictionary<Type, object>> _seen = new();
    private readonly string _data = Directory.CreateTempSubdirectory("asswipe-server-tests").FullName;
    private uint _playerId;

    public Core Core => _server.Core;
    public Entity Player { get; }

    public OnlineServer()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "Assets", "Prototypes"))) { Directory.SetCurrentDirectory(dir.FullName); break; }
        Environment.SetEnvironmentVariable(GameServer.DataFolderVariable, _data);
        _server = new GameServer();
        _server.NetworkManager.Start();

        _messages.RegisterAllMessages(typeof(INetworkMessage).Assembly);
        _messages.Subscribe<AccountHelloMessage>((peer, hello) => _messages.SendMessage(peer!, LoginChannel.Seal(hello, new Credentials("wiring_tester", "correct horse battery"))!.Value));
        _messages.Subscribe<AssignedPlayerEntityMessage>((_, m) => _playerId = m.NetEntityId);
        var listener = new EventBasedNetListener();
        listener.NetworkReceiveEvent += (peer, reader, _, _) => Read(peer, reader);
        _client = new NetManager(listener) { AutoRecycle = true };
        _client.Start();
        _client.Connect("127.0.0.1", 7777, "AsswipeEngine_Key");
        if (!Until(() => _playerId != 0 && _seen.ContainsKey(_playerId))) throw new InvalidOperationException("The player never got in.");
        Core.NetworkEntityRegistry.TryGetEntity(new NetEntity(_playerId), out var player);
        Player = player;
    }

    public void Dispose()
    {
        _client.Stop();
        _server.NetworkManager.Stop();
        Directory.Delete(_data, recursive: true);
    }

    /// <summary>Makes the player an admin, or not.</summary>
    public void SetAdmin(bool admin) => _server.NetworkManager.ActiveSessions.Single().Account!.Admin = admin;

    public T System<T>() where T : EntitySystem => Core.SystemRegistry.GetSystem<T>();

    // ------------------------------------------------------------------ time

    public void Tick()
    {
        _client.PollEvents();
        _server.NetworkManager.PollEvents();
        Core.TickUpdate(1f / 60f);
        Thread.Sleep(1);
    }

    /// <summary>Lets the server run until something is so. False if it takes too long.</summary>
    public bool Until(Func<bool> so, double seconds = 10)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds; Tick())
            if (so()) return true;
        return so();
    }

    public void Run(int ticks) { for (int i = 0; i < ticks; i++) Tick(); }

    // ------------------------------------------------------------------ the player's side

    public uint IdOf(Entity e) => Core.NetworkEntityRegistry.TryGetNetId(e, out var id) ? id.Id : 0;

    public void Send<T>(T message) where T : INetworkMessage => _messages.SendMessage(_client.FirstPeer, message);

    /// <summary>What the player was last told about one component, or null.</summary>
    public T? Seen<T>(uint id) where T : struct => _seen.TryGetValue(id, out var parts) && parts.TryGetValue(typeof(T), out var part) ? (T)part : null;

    private void Read(NetPeer peer, NetDataReader reader)
    {
        switch ((PacketType)reader.GetByte())
        {
            case PacketType.Message:
                _messages.InvokeHandler(peer, reader);
                break;
            case PacketType.EntitySpawnSync:
                foreach (uint id in Enumerable.Range(0, reader.GetUShort()).Select(_ => reader.GetUInt()).ToList()) ReadParts(id, reader);
                break;
            case PacketType.WorldStateSync:
                for (int left = reader.GetUShort(); left > 0; left--) ReadParts(reader.GetUInt(), reader);
                break;
            case PacketType.ComponentRemoveSync:
                for (int left = reader.GetUShort(); left > 0; left--)
                {
                    uint id = reader.GetUInt();
                    foreach (string name in Enumerable.Range(0, reader.GetUShort()).Select(_ => reader.GetString()).ToList())
                        if (_seen.TryGetValue(id, out var parts) && typeof(INetworkMessage).Assembly.GetType(name) is { } type) parts.Remove(type);
                }
                break;
            case PacketType.EntityDespawnSync:
                for (int left = reader.GetUShort(); left > 0; left--) _seen.Remove(reader.GetUInt());
                break;
        }
    }

    private void ReadParts(uint id, NetDataReader reader)
    {
        if (!_seen.TryGetValue(id, out var parts)) _seen[id] = parts = new();
        for (int left = reader.GetUShort(); left > 0; left--)
        {
            string name = reader.GetString();
            var type = typeof(INetworkMessage).Assembly.GetType(name) ?? throw new InvalidOperationException($"'{name}' can't be read.");
            parts[type] = EntityComponentHelper.ReadComponentBoxed(type, reader);
        }
    }

    // ------------------------------------------------------------------ things

    public Entity Spawn(string prototype, Vector3 fromPlayer)
    {
        var at = Player.Get<TransformComponent>().Position;
        return _server.EntityManager.SpawnReplicated(Core.World, prototype, new Vector3((float)at.X, (float)at.Y, (float)at.Z) + fromPlayer);
    }

    /// <summary>What is in the player's active hand.</summary>
    public Entity Held => ItemPlacements.In(Core.World, Player).FirstOrDefault(i => ItemPlacements.InActiveHand(Core.World, Player, i), Entity.Null);

    /// <summary>Empties the player's hands, and puts a new item into the active one.</summary>
    public Entity Hold(string prototype)
    {
        EmptyHands();
        var item = Spawn(prototype, Vector3.Zero);
        Give(item);
        return item;
    }

    public void Give(Entity item)
    {
        var place = new ItemPlacementComponent { Kind = PlacementKind.Hand, Holder = Player, Hands = 1u << ItemPlacements.ActiveHand(Player), Revision = 1 };
        if (item.Has<ItemPlacementComponent>()) item.Set(place);
        else item.Add(place);
    }

    public void EmptyHands()
    {
        foreach (var item in ItemPlacements.In(Core.World, Player).Where(i => i.Get<ItemPlacementComponent>().Kind == PlacementKind.Hand))
            _server.EntityManager.DespawnReplicated(System<Asswipe.Server.Systems.ItemServerSystem>(), item);
    }
}
