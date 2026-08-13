using System.Numerics;
using Asswipe.Engine;
using Asswipe.Engine.Components;

namespace Asswipe;

public class GameApp : EngineApp
{
    public GameApp() : base("Asswipe Engine - Flecs C# Vulkan Rasterizer", 1280, 720) { }

    protected override void OnStartup()
    {
        base.OnStartup();

        // 1. Import OBJ/FBX Meshes into GPU Memory via Engine
        uint loadedMeshId = MeshManager.GetOrLoadMesh("Assets/Models/character.obj");

        // 2. Spawn Entities from YAML Prototypes
        var overrides = new Dictionary<string, object>
        {
            { "position", new Vector3(0, 3, -5f) }
        };

        for (int i = 0; i < 5; i++)
        {
            var playerEntity = Core.SpawnFromPrototype("PlayerEntity", overrides);
            overrides = new Dictionary<string, object>
            {
                { "position", new Vector3(-5 + 3 * i, 2 * i, -i - 5f) }
            };
            //playerEntity.InspectEntity($"Spawned Cube {i}", Core.Instance.ComponentRegistry);
            playerEntity.Set(new MeshComponent { MeshId = loadedMeshId, MaterialId = 1 });
        }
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