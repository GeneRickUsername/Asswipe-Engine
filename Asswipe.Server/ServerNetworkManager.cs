using System.Collections.Concurrent;
using Asswipe.Shared.Network;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Server;

public class ServerNetworkManager : EngineClass
{
    private NetManager? _netServer;
    private const int Port = 7777;
    private const string AppConnectionKey = "AsswipeEngine_Key";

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

            // TODO: Instantiate or assign a player/camera entity for this session here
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
                    responseWriter.Put(_sessions.Count());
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