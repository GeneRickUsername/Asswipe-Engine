using Asswipe.Engine.Components.Context;
using Asswipe.Engine.Managers;
using Asswipe.Engine.Physics;
using Asswipe.Engine.Pipelines;
using Asswipe.Engine.YAML;
using Silk.NET.Vulkan;
using static Flecs.NET.Bindings.flecs;

namespace Asswipe.Engine;

public sealed class Core : EngineClass, IDisposable
{
    public static Core Instance { get; private set; } = null!;
    public PhysicsContext PhysicsContext { get; private set; } = null!;

    public World World { get; }
    public IComponentRegistry ComponentRegistry { get; }
    public PrototypeManager PrototypeManager { get; }
    public SystemRegistry SystemRegistry { get; }
    public Entity PrePhysicsPipeline { get; }
    public Entity PhysicsPipeline { get; }
    public Entity PostPhysicsPipeline { get; }
    public Entity RenderPipeline { get; }
    public Entity ShadowPipeline { get; }

    private double _elapsedTime;
    private const double PhysicsStartDelay = 10.0;
    public Core(
        EngineApp engine,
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
        PhysicsContext = new PhysicsContext();

        // Register all managers into ECS context
        PrototypeManager.LoadPrototypesFromDirectory(prototypesDirectory);
        SystemRegistry.AutoRegisterAllSystems(engine, this, World);
        engine.DrawSplashText("Compiling shader prototypes...");
        PrototypeManager.CompileShaderPrototypes(engine, engine.PipelineManager);

        World.Set<EcsRest>(default);
        engine.DrawSplashText("Building FLECS Pipelines...", 0.0f);
        PrePhysicsPipeline = World.Pipeline().With<PrePhysicsPipeline>().Build();
        engine.DrawSplashText("Building FLECS Pipelines...", 0.20f);
        PhysicsPipeline = World.Pipeline().With<PhysicsPipeline>().Build();
        engine.DrawSplashText("Building FLECS Pipelines...", 0.40f);
        PostPhysicsPipeline = World.Pipeline().With<PostPhysicsPipeline>().Build();
        engine.DrawSplashText("Building FLECS Pipelines...", 0.50f);
        RenderPipeline = World.Pipeline().With<RenderPipeline>().Build();
        engine.DrawSplashText("Building FLECS Pipelines...", 0.80f);
        ShadowPipeline = World.Pipeline().With<ShadowPipeline>().Build();
        engine.DrawSplashText("Building FLECS Pipelines...", 1);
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