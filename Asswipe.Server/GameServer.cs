using System.Diagnostics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;

namespace Asswipe.Server;

public class GameServer : EngineClass
{
    private bool _isRunning;
    private Thread? _serverThread;

    public Core Core;
    public ServerEntityManager EntityManager;
    public ServerNetworkManager NetworkManager;
    public MapSystem Maps = null!;
    public string MapId { get; }

    public const string DefaultMap = "Arena";
    /// <summary>The environment variable naming the folder for saved server data.</summary>
    public const string DataFolderVariable = "ASSWIPE_DATA_DIR";

    public static string DataFolder =>
        Environment.GetEnvironmentVariable(DataFolderVariable) is { Length: > 0 } folder
            ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "AsswipeEngine", "server");

    public static string AccountsPath => Path.Combine(DataFolder, "accounts.json");

    /// <param name="mapId">Map in Assets/Maps (file name without extension) or a path.</param>
    public GameServer(string mapId = DefaultMap)
    {
        MapId = mapId;
        Core = new Core(true);
        Core.NetworkDirtyManager.IsServer = true; // component dirtying only replicates on the server
        EntityManager = new ServerEntityManager();
        NetworkManager = new ServerNetworkManager();
        NetworkManager.Accounts = new Asswipe.Shared.Network.Accounts.AccountStore(AccountsPath);
        NetworkManager.Key = Asswipe.Shared.Network.Accounts.ServerKey.LoadOrCreate(Path.Combine(DataFolder, "server.key"));
        Core.RegisterSystems();
        IoCManager.InjectAllRegistered();
        Core.Initialize();
        LogInfo("Core Initialized");

        // The server is the authority: it loads the map (boxes it ray-casts for movement, lanes, zones, spawns, props) and
        // populates enemy spawns; every map entity is replicated. Players are spawned per connection (ServerNetworkManager).
        Maps = Core.SystemRegistry.GetSystem<MapSystem>();
        Maps.EntitySpawned = e => EntityManager.RegisterReplicated(e);
        if (!Maps.Load(mapId, mapInit: true, out string error))
        {
            LogError($"{error} Falling back to the test map.");
            foreach (var e in Core.SpawnMapFromFilePath("Assets/Maps/test.yml").Values) EntityManager.RegisterReplicated(e);
        }
        else LogInfo($"Loaded map '{Maps.CurrentMapId}'");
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
}