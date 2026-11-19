using System.Collections.Concurrent;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Engine;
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

    // Arch World reference (injected or assigned during server initialization)
    private NetManager? _netServer;
    private const int Port = 7777;
    private const string AppConnectionKey = "AsswipeEngine_Key";

    private readonly static ProtoId<EntityPrototype> PlayerPrototype = "Camera";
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

        // 2. Track peer connected (Create Session)
        listener.PeerConnectedEvent += peer =>
        {
            var session = new ClientSession(peer);
            _sessions[peer] = session;
            LogInfo($"Session created for peer: {peer.Address}");

            // Pass the Arch world instance into SpawnReplicated
            Entity playerEntity = _entity.SpawnReplicated(_core.World, PlayerPrototype, new Vector3(0, 5, 0));

            if (playerEntity != default && playerEntity.IsAlive() && _net.TryGetNetId(playerEntity, out NetEntity netEntity))
            {
                // Bind entity to session so ServerPvsSystem can track it immediately
                session.CameraEntity = netEntity;

                // Send assignment packet to this specific client
                var assignMsg = new AssignedPlayerEntityMessage
                {
                    NetEntityId = netEntity.Id
                };

                _message.SendMessage(_netServer, peer, assignMsg, DeliveryMethod.ReliableOrdered);
                LogInfo($"Spawned and assigned player entity (NetId: {netEntity.Id}) to peer {peer.Address}");
            }
        };

        // 3. Track client disconnections (Remove Session)
        listener.PeerDisconnectedEvent += (peer, disconnectInfo) =>
        {
            _sessions.TryRemove(peer, out _);
            LogInfo($"Client disconnected: {peer.Address}, Reason: {disconnectInfo.Reason}");
        };

        // 4. Handle incoming gameplay packets
        listener.NetworkReceiveEvent += (peer, reader, channelNumber, deliveryMethod) =>
        {
            // TODO: Read player inputs / actions
        };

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