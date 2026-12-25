
namespace Asswipe.IntegrationTests.Scenarios;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Contains("-probe")) return Probe();
        int at = Array.IndexOf(args, "-scenario");
        string name = at >= 0 && at + 1 < args.Length ? args[at + 1] : "";
        var found = ScenarioRegistry.All().Where(s => s.Name == name).ToArray();
        if (found.Length != 1)
        {
            Console.Error.WriteLine(found.Length == 0
                ? $"unknown scenario '{name}'"
                : $"scenario '{name}' is claimed by {string.Join(", ", found.Select(s => s.Type.Name))}");
            return 2;
        }
        ScenarioDriverSystem.Script = found[0].Run();
        using var app = new ScenarioApp(small: found[0].Small);
        app.InitializeAndRun();
        return Report.Fails == 0 ? 0 : 1;
    }

    /// <summary>Checks the machine can open the game's window (GLFW on the current display), and says why not.</summary>
    private static unsafe int Probe()
    {
        Console.WriteLine($"DISPLAY={Environment.GetEnvironmentVariable("DISPLAY")} WAYLAND_DISPLAY={Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")}");
        try
        {
            var glfw = Silk.NET.GLFW.Glfw.GetApi();
            bool ok = glfw.Init();
            var code = glfw.GetError(out byte* description);
            Console.WriteLine($"glfwInit {(ok ? "ok" : "FAILED")} {code} {(description != null ? System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)description) : "")}");
            return ok ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("GLFW load failed: " + ex);
            return 1;
        }
    }
}

