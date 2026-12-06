using Asswipe.Client.Engine;

namespace Asswipe.Client;

public class GameApp : EngineApp
{
    public GameApp(int width, int height, string title = "Asswipe Engine") : base(width, height, title) { }

    protected override void OnStartup()
    {
        base.OnStartup();
        //var spawnedEntities = Core.SpawnMapFromFilePath("Assets/Maps/test.yml");
    }
}
