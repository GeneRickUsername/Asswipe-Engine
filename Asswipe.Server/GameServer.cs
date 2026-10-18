using System.Diagnostics;
using Asswipe.Shared.Engine;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Server;

public class GameServer : EngineClass
{
    private NetManager? _netServer;
    private bool _isRunning;
    private Thread? _serverThread;

    private const int Port = 7777;
    private const string AppConnectionKey = "AsswipeEngine_Key";

    public Core Core = new();

    public void Start()
    {
        if (_isRunning) return;

        var listener = new EventBasedNetListener();

        // 1. Handle incoming connection requests from clients
        listener.ConnectionRequestEvent += request =>
        {
            string clientKey = string.Empty;
            try
            {
                // Read the connection key sent via NetManager.Connect(..., writer) using request.Data
                clientKey = request.Data.GetString();
            }
            catch
            {
                // Malformed connection payload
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

        // 2. Track client disconnections (NetPeer uses .Address instead of .RemoteEndPoint)
        listener.PeerDisconnectedEvent += (peer, disconnectInfo) =>
        {
            LogInfo($"Client disconnected: {peer.Address}, Reason: {disconnectInfo.Reason}");
        };

        // 3. Handle gameplay packets sent from connected clients
        listener.NetworkReceiveEvent += (peer, reader, channelNumber, deliveryMethod) =>
        {
            // TODO: Read incoming player inputs or actions here
        };

        // 4. Handle LAN server discovery requests broadcasted by clients
        listener.NetworkReceiveUnconnectedEvent += (remoteEndPoint, reader, messageType) =>
        {
            try
            {
                string msg = reader.GetString();
                if (msg == "DISCOVER_REQUEST")
                {
                    var responseWriter = new NetDataWriter();
                    responseWriter.Put("Asswipe Official Dev Server");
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
            UpdateTime = 15 // Network poll frequency in ms
        };

        if (!_netServer.Start(Port))
        {
            LogError($"Failed to bind to port {Port}. Is another instance running?");
            return;
        }

        _isRunning = true;
        _serverThread = new Thread(ServerLoop)
        {
            IsBackground = true,
            Name = "Asswipe_Server_Thread"
        };
        _serverThread.Start();

        LogInfo($"Started successfully on port {Port}");
    }

    private void ServerLoop()
    {
        Core.Initialize();
        LogInfo("Core Initialized");
        Stopwatch stopwatch = Stopwatch.StartNew();
        long previousTicks = stopwatch.ElapsedTicks;
        double frequency = Stopwatch.Frequency;

        const double targetTickRate = 60.0;
        long targetTicksPerFrame = (long)(frequency / targetTickRate);

        while (_isRunning && _netServer != null)
        {
            long currentTicks = stopwatch.ElapsedTicks;
            long deltaTicks = currentTicks - previousTicks;
            previousTicks = currentTicks;

            float dt = (float)(deltaTicks / frequency);
            if (dt > 0.1f) dt = 0.016f; // Clamp frame spikes during debugging pauses

            // 1. Process network packets and events
            _netServer.PollEvents();

            // 2. Tick world simulation (physics, entities, state broadcasts)
            TickWorld(dt);

            // 3. High-precision pacing to maintain steady 60Hz tick rate
            long elapsedPerFrame = stopwatch.ElapsedTicks - currentTicks;
            if (elapsedPerFrame < targetTicksPerFrame)
            {
                int sleepMs = (int)((targetTicksPerFrame - elapsedPerFrame) * 1000 / frequency);
                if (sleepMs > 1)
                {
                    Thread.Sleep(sleepMs - 1);
                }
            }
        }

        _netServer?.Stop();
    }

    private void TickWorld(float deltaTime)
    {
        Core.TickUpdate(deltaTime);
    }

    public void Stop()
    {
        if (!_isRunning) return;

        _isRunning = false;
        _serverThread?.Join(1500); // Wait gracefully for thread termination
        _netServer?.Stop();

        LogInfo("Network manager stopped.");
    }
}