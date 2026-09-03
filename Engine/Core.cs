using Asswipe.Engine.Managers;
using Asswipe.Engine.Pipelines;
using Asswipe.Engine.YAML;
using Silk.NET.Vulkan;
using static Flecs.NET.Bindings.flecs;

namespace Asswipe.Engine;

public sealed class Core : EngineClass, IDisposable
{
    public static Core Instance { get; private set; } = null!;

    public World World { get; }
    public IComponentRegistry ComponentRegistry { get; }
    public PrototypeManager PrototypeManager { get; }
    public SystemRegistry SystemRegistry { get; }
    public Entity ShadowPipeline { get; }

    public Core(
        Vk vk,
        VulkanMeshManager meshManager,
        VulkanTextureManager textureManager,
        VulkanMaterialManager materialManager,
        string prototypesDirectory = "Prototypes")
    {
        Instance = this;
        World = World.Create();

        World.Import<Ecs.Meta>();
        World.Import<Ecs.Units>();
        World.Import<Ecs.Stats>();

        ComponentRegistry = new ComponentRegistry();
        PrototypeManager = new PrototypeManager(World, ComponentRegistry);
        SystemRegistry = new SystemRegistry();

        // Register all managers into ECS context
        World.Set(new EngineContext
        {
            Vk = vk,
            MeshManager = meshManager,
            TextureManager = textureManager,
            MaterialManager = materialManager,
            PrototypeManager = PrototypeManager,
        });

        PrototypeManager.LoadPrototypesFromDirectory(prototypesDirectory);
        SystemRegistry.AutoRegisterAllSystems(World);

        World.Set<EcsRest>(default);
        ShadowPipeline = World.Pipeline().With<ShadowPipeline>().Build();
    }

    public Entity SpawnFromPrototype(string protoName, Dictionary<Type, Dictionary<string, object>>? fieldOverrides = null)
    {
        return PrototypeManager.SpawnFromPrototype(protoName, fieldOverrides);
    }

    public Dictionary<int, Entity> SpawnMapFromFilePath(string filePath) => PrototypeManager.SpawnMapFromFilePath(filePath);

    public void Tick(float deltaTime)
    {
        World.Progress(deltaTime);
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