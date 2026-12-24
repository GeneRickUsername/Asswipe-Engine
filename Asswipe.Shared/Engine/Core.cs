using Asswipe.Shared.Data.Spills;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Data.Reactions;
using Asswipe.Shared.Data.Substances;
using Asswipe.Shared.Network;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Blocks;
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

    /// <summary>What each kind of block looks like, blocks and seals.</summary>
    public BlockCatalog Blocks { get; }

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

    private double _elapsedTime;
    private const double PhysicsStartDelay = 10.0;
    public bool IsServer;

    public Core(bool server = false)
    {
        IsServer = server;
        Instance = this;

        // 1. Create a clean Arch World instance (no plugin imports required)
        World = World.Create();

        ComponentRegistry = new ComponentRegistry();
        PrototypeManager = new PrototypeManager(World, ComponentRegistry);
        PoseCache = new PoseCache(PrototypeManager);
        IoCManager.Register(PoseCache);
        Blocks = new BlockCatalog(id => PrototypeManager.TryIndex<BlockPrototype>(id));
        Substances = new SubstanceCatalog(PrototypeManager);
        Reactions = new ReactionCatalog(PrototypeManager, Substances);
        SystemRegistry = new SystemRegistry();
        NetworkEntityRegistry = new NetworkEntityRegistry();
        NetworkMessageManager = new NetworkMessageManager();
        NetworkDirtyManager = new NetworkDirtyManager();
        NetworkMessageManager.RegisterAllMessages(typeof(INetworkMessage).Assembly);
        PhysicsContext = new PhysicsContext();
        WorldQuery = new MapCollisionQuery(World, Blocks, Piles) { Ground = () => Ground };
    }

    public void Initialize(string prototypesDirectory = "Assets/Prototypes")
    {
        PrototypeManager.LoadPrototypesFromDirectory(prototypesDirectory);
    }

    public void RegisterSystems()
    {
        SystemRegistry.AutoRegisterAllSystems(this, World);
        EventBus.Initialize(SystemRegistry.GetAllSystems());
    }

    public Entity SpawnFromPrototype(string protoName, Dictionary<Type, Dictionary<string, object>>? fieldOverrides = null)
    {
        return PrototypeManager.SpawnFromPrototype(protoName, fieldOverrides);
    }

    public void TickUpdate(float deltaTime)
    {
        _elapsedTime += deltaTime;

        // 2. Drive your systems via your SystemRegistry phases instead of Flecs pipelines
        SystemRegistry.RunPrePhysics(deltaTime);
        SystemRegistry.RunMain(deltaTime);

        if (_elapsedTime >= PhysicsStartDelay)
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