using System.Diagnostics;
using Arch.Core;
using Asswipe.Server.Services;
using Asswipe.Shared.Engine;

namespace Asswipe.Server;

public class GameServer : EngineClass
{
    private bool _isRunning;
    private Thread? _serverThread;

    public Core Core;
    public ServerEntityManager EntityManager;
    public ServerNetworkManager NetworkManager;
    public ServerMapLoader MapLoader;

    public GameServer()
    {
        Core = new Core(true);
        EntityManager = new ServerEntityManager();
        NetworkManager = new ServerNetworkManager();
        Core.RegisterSystems();
        IoCManager.InjectAllRegistered();
        Core.Initialize();
        LogInfo("Core Initialized");
        var spawnedEntities = SpawnMapFromFilePath("Assets/Maps/test.yml");
        LogInfo("Loaded Test Map");
    }

    public void Start()
    {
        if (_isRunning) return;

        // 1. Start the Network Layer
        NetworkManager.Start();

        // 2. Start the Simulation Loop Thread
        _isRunning = true;
        _serverThread = new Thread(ServerLoop)
        {
            IsBackground = true,
            Name = "Asswipe_Server_Thread"
        };
        _serverThread.Start();

        LogInfo("GameServer fully initialized and running.");
    }

    private void ServerLoop()
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        long previousTicks = stopwatch.ElapsedTicks;
        double frequency = Stopwatch.Frequency;

        const double targetTickRate = 60.0;
        long targetTicksPerFrame = (long)(frequency / targetTickRate);

        while (_isRunning && NetworkManager.IsRunning)
        {
            long currentTicks = stopwatch.ElapsedTicks;
            long deltaTicks = currentTicks - previousTicks;
            previousTicks = currentTicks;

            float dt = (float)(deltaTicks / frequency);
            if (dt > 0.1f) dt = 0.016f; // Clamp frame spikes during debugging pauses

            // 1. Process network packets and events
            NetworkManager.PollEvents();

            // 2. Tick world simulation (physics, entities, logic)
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

        NetworkManager.Stop();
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
        NetworkManager.Stop();

        LogInfo("GameServer shutdown complete.");
    }

    public Dictionary<int, Entity> SpawnMapFromFilePath(string mapFilePath)
    {
        if (!File.Exists(mapFilePath))
        {
            LogError($"Map file path not found: '{mapFilePath}'");
            return new Dictionary<int, Entity>();
        }

        string rawYaml = File.ReadAllText(mapFilePath);
        var mapLoader = new ServerMapLoader(Core.World, Core.PrototypeManager);
        return mapLoader.LoadMapFromYaml(rawYaml);
    }
}