using System.Numerics;
using Asswipe.Engine;
using Asswipe.Engine.Components;

namespace Asswipe;

public class GameApp : EngineApp
{
    public GameApp() : base("Asswipe Engine - Flecs C# Vulkan Rasterizer", 1280, 720) { }

    protected override void OnStartup()
    {
        // 1. Import OBJ/FBX Meshes into GPU Memory via Engine
        uint loadedMeshId = MeshManager.GetOrLoadMesh("Assets/Models/character.obj");

        // 2. Spawn Entities from YAML Prototypes
        var overrides = new Dictionary<string, object>
        {
            { "position", new Vector3(0, 0, -5f) }
        };

        var playerEntity = Core.SpawnFromPrototype("PlayerEntity", overrides);
        playerEntity.InspectEntity("Spawned Cube", Core.Instance.ComponentRegistry);
        playerEntity.Set(new MeshComponent { MeshId = loadedMeshId, MaterialId = 1 });
    }

    protected override void OnUpdate(float deltaTime)
    {
        // Custom game loop logic (input reading, state transitions, etc.)
    }
}

public class Program
{
    public static void Main(string[] args)
    {
        using var app = new GameApp();
        app.Run();
    }
}