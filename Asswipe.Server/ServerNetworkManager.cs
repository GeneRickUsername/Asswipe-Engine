using System.Collections.Concurrent;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Network;
using Asswipe.Shared.Network.Messages;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Server;

public class ServerNetworkManager : EngineClass
{
    [Dependency] private readonly ServerEntityManager _entity = default!;
    [Dependency] private readonly NetworkEntityRegistry _net = default!;
    [Dependency] private readonly NetworkMessageManager _message = default!;
    [Dependency] private readonly Core _core = default!;
    // Systems register after this manager is constructed (and injected), so look MapSystem up when needed.
    private MapSystem _maps => _core.SystemRegistry.GetSystem<MapSystem>();

    // Arch World reference (injected or assigned during server initialization)
    private NetManager? _netServer;
    private const int Port = 7777;
    private const string AppConnectionKey = "AsswipeEngine_Key";

    /// <summary>What a connecting client plays: the character with the pole + camera rig (Assets/Prototypes/PlayerCharacter.yml).</summary>
    public static string PlayerPrototype = "PlayerCharacter";
    // Track active client sessions thread-safely
    private readonly ConcurrentDictionary<NetPeer, ClientSession> _sessions = new();
    public IEnumerable<ClientSession> ActiveSessions => _sessions.Values;

    public bool IsRunning => _netServer != null && _netServer.IsRunning;

    public void Start()
    {
        var listener = new EventBasedNetListener();

        // 1. Handle incoming connection requests
        listener.ConnectionRequestEvent += request =>
        {
            string clientKey = string.Empty;
            try
            {
                clientKey = request.Data.GetString();
            }
            catch
            {
                // Malformed payload
            }

            if (clientKey == AppConnectionKey)
            {
                request.Accept();
                LogInfo($"Client connection accepted from: {request.RemoteEndPoint}");
            }
            else
            {
                LogInfo($"Rejected connection from {request.RemoteEndPoint}: Invalid connection key.");
                request.Reject();
            }
        };

        // 2. Track peer connected: create the session and spawn its character at a map player spawn.
        listener.PeerConnectedEvent += peer =>
        {
            var session = new ClientSession(peer);
            _sessions[peer] = session;
            LogInfo($"Session created for peer: {peer.Address}");
            SpawnPlayer(session);
        };

        // 3. Client gone: its character (and rig) goes too; PVS tells the other clients.
        listener.PeerDisconnectedEvent += (peer, disconnectInfo) =>
        {
            if (_sessions.TryRemove(peer, out var session) && session.PlayerEntity.IsAlive())
                _entity.DespawnReplicated(_maps, session.PlayerEntity);
            LogInfo($"Client disconnected: {peer.Address}, Reason: {disconnectInfo.Reason}");
        };

        // 4. Gameplay packets: [PacketType][...]. Messages (player input) are dispatched to their handlers.
        listener.NetworkReceiveEvent += (peer, reader, channelNumber, deliveryMethod) =>
        {
            if (reader.AvailableBytes < 1) return;
            var type = (PacketType)reader.GetByte();
            if (type == PacketType.Message)
            {
                try { _message.InvokeHandler(peer, reader); }
                catch (Exception ex) { LogWarning($"Bad message from {peer.Address}: {ex.Message}"); }
            }
        };
        _message.Subscribe<PlayerInputMessage>(OnPlayerInput);

        // 5. Handle LAN server discovery broadcasts
        listener.NetworkReceiveUnconnectedEvent += (remoteEndPoint, reader, messageType) =>
        {
            try
            {
                string msg = reader.GetString();
                if (msg == "DISCOVER_REQUEST")
                {
                    var responseWriter = new NetDataWriter();
                    responseWriter.Put("Asswipe Official Dev Server");
                    responseWriter.Put(_sessions.Count);
                    _netServer?.SendUnconnectedMessage(responseWriter, remoteEndPoint);
                }
            }
            catch
            {
                // Ignore invalid packets
            }
        };

        // Initialize NetManager
        _netServer = new NetManager(listener)
        {
            AutoRecycle = true,
            UnconnectedMessagesEnabled = true,
            BroadcastReceiveEnabled = true,
            UpdateTime = 15
        };

        if (!_netServer.Start(Port))
        {
            LogError($"Failed to bind to port {Port}. Is another instance running?");
            return;
        }

        LogInfo($"Network manager started successfully on port {Port}");
    }

    /// <summary>
    /// Spawns <see cref="PlayerPrototype"/> at the map's next player spawn, replicates it, centres the session's PVS on it
    /// and tells the client which entity is theirs (AssignedPlayerEntityMessage). The character is not PlayerControlled on
    /// the server: its intents come from that client's PlayerInputMessages.
    /// </summary>
    public Entity SpawnPlayer(ClientSession session)
    {
        var site = _maps.FindSpawn(SpawnKind.Player);
        string proto = site.Prototype.Length > 0 ? site.Prototype : PlayerPrototype;
        Entity player = _maps.SpawnCharacter(proto, site.Position, site.YawDegrees, playerControlled: false);
        if (!player.IsAlive()) { LogError($"Could not spawn '{proto}' for {session.Peer.Address}."); return Entity.Null; }

        player.Add(new Asswipe.Shared.Components.Player.InputAckComponent());
        NetEntity netEntity = _entity.RegisterReplicated(player);
        session.PlayerEntity = player;
        session.CameraEntity = netEntity;
        _message.SendMessage(_netServer!, session.Peer, new AssignedPlayerEntityMessage { NetEntityId = netEntity.Id }, DeliveryMethod.ReliableOrdered);
        LogInfo($"Spawned '{proto}' (NetId {netEntity.Id}) for {session.Peer.Address} at {site.Position}.");
        return player;
    }

    private void OnPlayerInput(NetPeer? peer, PlayerInputMessage input)
    {
        if (peer == null || !_sessions.TryGetValue(peer, out var session)) return;
        Entity e = session.PlayerEntity;
        if (!e.IsAlive()) return;
        if (input.Sequence != 0 && input.Sequence <= session.LastInputSequence) return; // stale / duplicate
        session.LastInputSequence = input.Sequence;
        PlayerInputApplier.Apply(e, input);
        if (e.Has<Asswipe.Shared.Components.Player.InputAckComponent>())
            e.Get<Asswipe.Shared.Components.Player.InputAckComponent>().Received = input.Sequence; // acked after the tick simulates it
    }

    public void PollEvents()
    {
        _netServer?.PollEvents();
    }

    public void Stop()
    {
        _netServer?.Stop();
        _sessions.Clear();
        LogInfo("Network manager stopped.");
    }
}