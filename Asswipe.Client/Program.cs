using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace Asswipe.Client;

public class Program
{
    public static void Main(string[] args)
    {
        var options = WindowOptions.Default with
        {
            Size = new Vector2D<int>(1280, 720),
            Title = "Asswipe Engine"
        };

        using var window = Window.Create(options);
        GameApp? app = null;

        window.Load += () =>
        {
            // Grab the native Win32 HWND from the Silk.NET window
            nint hwnd = window.Native!.Win32!.Value.Hwnd;
            app = new GameApp(hwnd, window.Size.X, window.Size.Y);

            // Run your engine initialization/loop here
            app.InitializeAndRun(true);
        };

        window.Closing += () => app?.Dispose();
        window.Run();
    }
}
