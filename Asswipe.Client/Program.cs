namespace Asswipe.Client;

public class Program
{
    public static void Main(string[] args)
    {
        // Writes the planet ground textures to a folder and exits, without opening the game.
        int bakeArg = Array.IndexOf(args, "--bake-ground");
        if (bakeArg >= 0)
        {
            string folder = bakeArg + 1 < args.Length ? args[bakeArg + 1] : Graphics.GroundTextureGenerator.Folder;
            Graphics.GroundTextureGenerator.Bake(folder);
            Console.WriteLine($"Baked ground textures to {Path.GetFullPath(folder)}");
            return;
        }

        // GameApp owns the GLFW window, the Vulkan context and the main loop.
        using var app = new GameApp(1280, 720);
        app.InitializeAndRun();
    }
}
