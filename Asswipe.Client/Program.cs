using Asswipe.Client.Engine;

namespace Asswipe.Client;

public class GameApp : EngineApp
{
    public GameApp() : base("Asswipe Engine Client", 1280, 720) { }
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
