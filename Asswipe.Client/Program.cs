namespace Asswipe.Client;

public class Program
{
    public static void Main(string[] args)
    {
        // GameApp owns the GLFW window, the Vulkan context and the main loop.
        using var app = new GameApp(1280, 720);
        app.InitializeAndRun(standalone: true);
    }
}
