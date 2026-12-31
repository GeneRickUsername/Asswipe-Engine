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

        // CLI screenshot mode: --screenshot <mapId> <out.png> [frames]
        int shotArg = Array.IndexOf(args, "--screenshot");
        if (shotArg >= 0)
        {
            string mapId = shotArg + 1 < args.Length ? args[shotArg + 1] : "Sky";
            string outPath = shotArg + 2 < args.Length ? args[shotArg + 2] : "screenshot.png";
            int frames = shotArg + 3 < args.Length && int.TryParse(args[shotArg + 3], out int f) ? f : 45;
            app.ConfigureScreenshot(mapId, outPath, frames);
        }

        // CLI 300-player live benchmark mode: --bench300 <mapId> [seconds] [proto] [mode]
        int benchArg = Array.IndexOf(args, "--bench300");
        if (benchArg >= 0)
        {
            string mapId = benchArg + 1 < args.Length ? args[benchArg + 1] : "Sky";
            float seconds = benchArg + 2 < args.Length && float.TryParse(args[benchArg + 2], out float sec) ? sec : 15f;
            string proto = benchArg + 3 < args.Length && !args[benchArg + 3].StartsWith("--") ? args[benchArg + 3] : "BlueHeavyTrooper";
            string mode = benchArg + 4 < args.Length && !args[benchArg + 4].StartsWith("--") ? args[benchArg + 4] : "normal";
            app.ConfigureBench300(mapId, seconds, proto, mode);
        }

        // CLI live multiplayer replication test: --nettest <host:port> <user> <pass> [seconds] [moveX]
        int netArg = Array.IndexOf(args, "--nettest");
        if (netArg >= 0)
        {
            string address = netArg + 1 < args.Length ? args[netArg + 1] : "127.0.0.1:7777";
            string user = netArg + 2 < args.Length ? args[netArg + 2] : "TesterA";
            string pass = netArg + 3 < args.Length ? args[netArg + 3] : "testpass123";
            float seconds = netArg + 4 < args.Length && float.TryParse(args[netArg + 4], out float sec) ? sec : 8f;
            float moveX = netArg + 5 < args.Length && float.TryParse(args[netArg + 5], out float mx) ? mx : 1f;
            app.ConfigureNetTest(address, user, pass, seconds, moveX);
        }

        // CLI animation reference capture modes: --capture-anim-refs <outDir> | --capture-anim-cycles <outDir>
        int animRefArg = Array.IndexOf(args, "--capture-anim-refs");
        if (animRefArg >= 0)
        {
            string outDir = animRefArg + 1 < args.Length ? args[animRefArg + 1] : "anim_refs";
            app.ConfigureAnimRefCapture(outDir, cyclesMode: false);
        }
        int animCyclesArg = Array.IndexOf(args, "--capture-anim-cycles");
        if (animCyclesArg >= 0)
        {
            string outDir = animCyclesArg + 1 < args.Length ? args[animCyclesArg + 1] : "anim_cycles";
            app.ConfigureAnimRefCapture(outDir, cyclesMode: true);
        }
        int swimCyclesArg = Array.IndexOf(args, "--capture-swim-cycles");
        if (swimCyclesArg >= 0)
        {
            string outDir = swimCyclesArg + 1 < args.Length ? args[swimCyclesArg + 1] : "swim_cycles";
            app.ConfigureAnimRefCapture(outDir, cyclesMode: false, swimMode: true);
        }
        int airCyclesArg = Array.IndexOf(args, "--capture-air-cycles");
        if (airCyclesArg >= 0)
        {
            string outDir = airCyclesArg + 1 < args.Length ? args[airCyclesArg + 1] : "air_cycles";
            app.ConfigureAnimRefCapture(outDir, cyclesMode: false, swimMode: false, airMode: true);
        }
        int combatCyclesArg = Array.IndexOf(args, "--capture-combat-cycles");
        if (combatCyclesArg >= 0)
        {
            string outDir = combatCyclesArg + 1 < args.Length ? args[combatCyclesArg + 1] : "combat_cycles";
            app.ConfigureAnimRefCapture(outDir, cyclesMode: false, swimMode: false, airMode: false, combatMode: true);
        }
        int weaponHandlingArg = Array.IndexOf(args, "--capture-weapon-handling");
        if (weaponHandlingArg >= 0)
        {
            string outDir = weaponHandlingArg + 1 < args.Length ? args[weaponHandlingArg + 1] : "weapon_handling";
            app.ConfigureAnimRefCapture(outDir, weaponHandlingMode: true);
        }

        app.InitializeAndRun();
    }
}
