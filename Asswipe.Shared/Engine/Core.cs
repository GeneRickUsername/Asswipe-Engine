using Asswipe.Shared.Network;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Pipelines;
using Asswipe.Shared.YAML;
using static Flecs.NET.Bindings.flecs;

namespace Asswipe.Shared.Engine;

public sealed class Core : EngineClass, IDisposable
{
    public static Core Instance { get; private set; } = null!;
    public PhysicsContext PhysicsContext { get; private set; } = null!;

    public World World { get; }
    public IComponentRegistry ComponentRegistry { get; }
    public PrototypeManager PrototypeManager { get; }
    public SystemRegistry SystemRegistry { get; }
    public NetworkEntityRegistry NetworkEntityRegistry { get; }
    public NetworkMessageManager NetworkMessageManager { get; }
    public NetworkDirtyManager NetworkDirtyManager { get; }
    public Entity PrePhysicsPipeline { get; }
    public Entity PhysicsPipeline { get; }
    public Entity PostPhysicsPipeline { get; }
    public Entity RenderPipeline { get; }
    public Entity ShadowPipeline { get; }

    private double _elapsedTime;
    private const double PhysicsStartDelay = 10.0;

    public Core(bool server = false)
    {
        Instance = this;
        World = World.Create();

        if (server)
        {
            World.Import<Ecs.Meta>();
            World.Import<Ecs.Units>();
            World.Import<Ecs.Stats>();
        }

        ComponentRegistry = new ComponentRegistry();
        PrototypeManager = new PrototypeManager(World, ComponentRegistry);
        SystemRegistry = new SystemRegistry();
        NetworkEntityRegistry = new NetworkEntityRegistry();
        NetworkMessageManager = new NetworkMessageManager();
        NetworkDirtyManager = new NetworkDirtyManager();
        NetworkMessageManager.RegisterAllMessages(typeof(INetworkMessage).Assembly);
        PhysicsContext = new PhysicsContext();

        World.Set<EcsRest>(default);
        PrePhysicsPipeline = World.Pipeline().With<PrePhysicsPipeline>().Build();
        PhysicsPipeline = World.Pipeline().With<PhysicsPipeline>().Build();
        PostPhysicsPipeline = World.Pipeline().With<PostPhysicsPipeline>().Build();
        RenderPipeline = World.Pipeline().With<RenderPipeline>().Build();
        ShadowPipeline = World.Pipeline().With<ShadowPipeline>().Build();
    }

    public void Initialize(string prototypesDirectory = "Assets/Prototypes")
    {
        PrototypeManager.LoadPrototypesFromDirectory(prototypesDirectory);
    }

    public void RegisterSystems()
    {
        SystemRegistry.AutoRegisterAllSystems(this, World);
        NetworkMessageManager.AutoRegisterAllEntitySystems(SystemRegistry, typeof(Program).Assembly);
    }

    public Entity SpawnFromPrototype(string protoName, Dictionary<Type, Dictionary<string, object>>? fieldOverrides = null)
    {
        return PrototypeManager.SpawnFromPrototype(protoName, fieldOverrides);
    }

    public Dictionary<int, Entity> SpawnMapFromFilePath(string filePath) => PrototypeManager.SpawnMapFromFilePath(filePath);

    public void TickUpdate(float deltaTime)
    {
        _elapsedTime += deltaTime;
        World.RunPipeline(PrePhysicsPipeline, deltaTime);
        World.Progress(deltaTime);
        if (_elapsedTime >= PhysicsStartDelay)
            World.RunPipeline(PhysicsPipeline, deltaTime);
        World.RunPipeline(PostPhysicsPipeline, deltaTime);
    }

    public void TickRender(float deltaTime)
    {
        World.RunPipeline(RenderPipeline, deltaTime);
    }

    public void RunShadowPass(float deltaTime)
    {
        World.RunPipeline(ShadowPipeline, deltaTime);
    }

    public void Dispose()
    {
        World.Dispose();
    }
}
