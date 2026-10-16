using Asswipe.Shared;

namespace Asswipe.Server;

public class GameApp : EngineApp
{
    public GameApp() : base("Asswipe Engine Server", 1280, 720) { }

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
        /*
        AppDomain.CurrentDomain.FirstChanceException += (sender, e) =>
        {
            Console.WriteLine($"[FirstChanceException] {e.Exception.GetType()}: {e.Exception.Message}");
            Console.WriteLine(e.Exception.StackTrace);
        };
        */
        using var app = new GameApp();
        app.Run();
    }
}