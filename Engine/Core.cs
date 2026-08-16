using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.YAML;
using Flecs.NET.Core;
using Silk.NET.Vulkan;
using static Flecs.NET.Bindings.flecs;

namespace Asswipe.Engine;

public sealed class Core : IDisposable
{
    public static Core Instance { get; private set; } = null!;

    public World World { get; }
    public IComponentRegistry ComponentRegistry { get; }
    public PrototypeManager PrototypeManager { get; }
    public SystemRegistry SystemRegistry { get; }

    public Core(Vk vk, VulkanMeshManager meshManager, string prototypesDirectory = "Prototypes")
    {
        Instance = this;
        World = World.Create();

        // Import standard C# module tags if required by your application
        World.Import<Ecs.Meta>();
        World.Import<Ecs.Units>();
        World.Import<Ecs.Stats>();

        ComponentRegistry = new ComponentRegistry();
        //ComponentRegistry.RegisterAllWithFlecs(World);
        PrototypeManager = new PrototypeManager(World, ComponentRegistry);
        SystemRegistry = new SystemRegistry();
        
        World.Set(new EngineContext
        {
            Vk = vk,
            MeshManager = meshManager,
            PrototypeManager = PrototypeManager,
        });

        PrototypeManager.LoadPrototypesFromDirectory(prototypesDirectory);
        SystemRegistry.AutoRegisterAllSystems(World);

        // Enable Flecs Rest API / Explorer
        World.Set<EcsRest>(default);
    }

    public Entity SpawnFromPrototype(string protoName, Dictionary<string, object>? fieldOverrides = null)
    {
        return PrototypeManager.SpawnFromPrototype(protoName, fieldOverrides);
    }

    public void Tick(float deltaTime)
    {
        //HierarchyDebugPrinter.PrintTree(World);
        World.Progress(deltaTime);
    }

    public void Dispose()
    {
        World.Dispose();
    }
}