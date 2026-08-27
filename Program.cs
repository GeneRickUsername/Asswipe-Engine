using System.Numerics;
using Asswipe.Engine;

namespace Asswipe;

public class GameApp : EngineApp
{
    public GameApp() : base("Asswipe Engine", 1280, 720) { }

    protected override void OnStartup()
    {
        base.OnStartup();
        var spawnedEntities = Core.SpawnMapFromFilePath("Assets/Maps/test.yml");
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