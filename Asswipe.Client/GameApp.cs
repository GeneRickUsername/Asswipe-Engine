using Asswipe.Client.Engine;

namespace Asswipe.Client;

public class GameApp : EngineApp
{
    // Accept the Avalonia HWND and dimensions from the editor window
    public GameApp(nint hwnd, int width, int height, string title = "Asswipe Engine") : base(hwnd, width, height, title) { }

    protected override void OnStartup()
    {
        base.OnStartup();
        //var spawnedEntities = Core.SpawnMapFromFilePath("Assets/Maps/test.yml");
    }
}