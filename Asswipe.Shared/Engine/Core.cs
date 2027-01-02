using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Network;
using Asswipe.Shared.Physics;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Engine;

public sealed class Core : EngineClass, IDisposable
{
    public static Core Instance { get; private set; } = null!;
    public PhysicsContext PhysicsContext { get; private set; } = null!;

    /// <summary>Static-geometry ray casts (map boxes by default; the client's Bepu system swaps in its statics).</summary>
    public IWorldQuery WorldQuery { get; set; } = null!;
    /// <summary>The ground of planets, once GroundSystem is there.</summary>
    public IGroundQuery? Ground { get; set; }
    /// <summary>Ray against characters (aim traces). Null until a system provides one.</summary>
    public CharacterRaycast? CharacterQuery { get; set; }

    public World World { get; }
    public IComponentRegistry ComponentRegistry { get; }
    public PrototypeManager PrototypeManager { get; }

    /// <summary>Compiled <c>PosePrototype</c> cache shared by every animation system (and the Animation Editor).</summary>
    public PoseCache PoseCache { get; }

    /// <summary>What each fluid, gas and powder weighs, how it holds heat, and when it changes state.</summary>
    public SubstanceCatalog Substances { get; }

    /// <summary>What substances that share a container turn into.</summary>
    public ReactionCatalog Reactions { get; }
    public SystemRegistry SystemRegistry { get; }
    public NetworkEntityRegistry NetworkEntityRegistry { get; }
    public NetworkMessageManager NetworkMessageManager { get; }
    public NetworkDirtyManager NetworkDirtyManager { get; }
    /// <summary>Heaps of powder that can be stood on.</summary>
    public PileMap Piles { get; } = new();
    /// <summary>Simulation and real-time clock (SS14-style <see cref="IGameTiming"/>).</summary>
    public IGameTiming Timing { get; }
    public bool IsServer;
    private readonly List<IGameModule> _gameModules = new();
    public IReadOnlyList<IGameModule> GameModules => _gameModules;

    public Core(bool server = false)
    {
        IsServer = server;
        Instance = this;

        Timing = new GameTiming();
        IoCManager.Register<IGameTiming>(Timing);

        // 1. Create a clean Arch World instance (no plugin imports required)
        World = World.Create();

        ComponentRegistry = new ComponentRegistry();
        PrototypeManager = new PrototypeManager(World, ComponentRegistry);
        PoseCache = new PoseCache(PrototypeManager);
        Substances = new SubstanceCatalog(PrototypeManager);
        Reactions = new ReactionCatalog(PrototypeManager, Substances);
        SystemRegistry = new SystemRegistry();
        NetworkEntityRegistry = new NetworkEntityRegistry();
        NetworkMessageManager = new NetworkMessageManager();
        NetworkDirtyManager = new NetworkDirtyManager();
        NetworkMessageManager.RegisterAllMessages(typeof(INetworkMessage).Assembly);
        PhysicsContext = new PhysicsContext();
        WorldQuery = new MapCollisionQuery(World, Piles) { Ground = () => Ground };
    }

    public void Initialize(string prototypesDirectory = "Assets/Prototypes")
    {
        if (string.Equals(prototypesDirectory, "Assets/Prototypes", StringComparison.OrdinalIgnoreCase) && AssetPaths.Overlays.Count > 0)
        {
            PrototypeManager.LoadPrototypesFromDirectories(AssetPaths.EnumerateDirectories(prototypesDirectory));
        }
        else
        {
            PrototypeManager.LoadPrototypesFromDirectory(prototypesDirectory);
        }

        // Load Excel (.xlsx), CSV, and TSV dialogue tables across base + game overlays
        foreach (string dlgDir in AssetPaths.EnumerateDirectories("Assets/Dialogue"))
            Asswipe.Shared.Dialogue.DialogueSpreadsheetLoader.LoadDirectoryInto(PrototypeManager, dlgDir);

        DiscoverGameModules();
        foreach (var mod in _gameModules) mod.OnPrototypesLoaded(this);
    }

    private void DiscoverGameModules()
    {
        if (_gameModules.Count > 0) return;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch { continue; }
            foreach (var t in types)
            {
                if (!typeof(IGameModule).IsAssignableFrom(t) || t.IsInterface || t.IsAbstract) continue;
                if (t.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    var mod = (IGameModule)Activator.CreateInstance(t)!;
                    _gameModules.Add(mod);
                    LogInfo($"Loaded Game Module: '{mod.Name}' ({t.FullName})");
                }
                catch (Exception ex)
                {
                    LogError($"Failed to initialize Game Module '{t.FullName}': {ex.Message}");
                }
            }
        }
    }

    public void RegisterSystems()
    {
        SystemRegistry.AutoRegisterAllSystems(this, World);
        EventBus.Initialize(SystemRegistry.GetAllSystems());
        foreach (var mod in _gameModules) mod.OnSystemsRegistered(this);
    }

    public Entity SpawnFromPrototype(string protoName, Dictionary<Type, Dictionary<string, object>>? fieldOverrides = null)
    {
        return PrototypeManager.SpawnFromPrototype(protoName, fieldOverrides);
    }

    public void TickUpdate(float deltaTime)
    {
        Timing.AdvanceFrame(deltaTime);
        if (Timing.Paused) return;

        // 2. Drive your systems via your SystemRegistry phases instead of Flecs pipelines
        SystemRegistry.RunPrePhysics(deltaTime);
        SystemRegistry.RunMain(deltaTime);
        SystemRegistry.RunPhysics(deltaTime);
        SystemRegistry.RunPostPhysics(deltaTime);
    }

    public void TickRender(float deltaTime)
    {
        SystemRegistry.RunRender(deltaTime);
    }

    public void TickOverlay(float deltaTime)
    {
        SystemRegistry.RunOverlay(deltaTime);
    }

    public void RunShadowPass(float deltaTime)
    {
        SystemRegistry.RunShadow(deltaTime);
    }

    public void Dispose()
    {
        World.Dispose();
    }
}