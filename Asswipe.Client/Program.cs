namespace Asswipe.Client;

public class Program
{
    public static void Main(string[] args)
    {
        // Mount a standalone game overlay (--game <folder-or-game.yml>) before Core/Systems initialize.
        Asswipe.Shared.Engine.GameManifest? gameManifest = null;
        int gameArg = Array.IndexOf(args, "--game");
        if (gameArg >= 0 && gameArg + 1 < args.Length)
        {
            gameManifest = Asswipe.Shared.Engine.GameManifest.Load(args[gameArg + 1]);
            gameManifest.Activate();
            Console.WriteLine($"[Game] Activated '{gameManifest.Title}' from {gameManifest.GameDirectory}");
        }

        // Release baker CLI: --bake-game <game.yml-or-dir> <outDir> [--skip-generated-textures|--include-generated-textures] [--maps MapA,MapB] [--zip [out.zip]]
        int bakeGameArg = Array.IndexOf(args, "--bake-game");
        if (bakeGameArg >= 0 && bakeGameArg + 2 < args.Length)
        {
            var manifest = Asswipe.Shared.Engine.GameManifest.Load(args[bakeGameArg + 1]);
            var opts = new Asswipe.Shared.Engine.BakeOptions
            {
                Manifest = manifest,
                OutputDirectory = args[bakeGameArg + 2],
                SkipGeneratedTextures = Array.IndexOf(args, "--include-generated-textures") < 0 && manifest.SkipGeneratedTextures
            };
            int mapsArg = Array.IndexOf(args, "--maps");
            if (mapsArg >= 0 && mapsArg + 1 < args.Length)
                opts.Maps.AddRange(args[mapsArg + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            int zipArg = Array.IndexOf(args, "--zip");
            if (zipArg >= 0)
            {
                string defaultZip = Path.GetFullPath(opts.OutputDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".zip";
                opts.ZipOutputPath = (zipArg + 1 < args.Length && !args[zipArg + 1].StartsWith("--")) ? args[zipArg + 1] : defaultZip;
            }

            var report = Asswipe.Shared.Engine.ReleaseBaker.Bake(opts);
            Console.WriteLine($"[Baker] Baked '{manifest.Name}' -> {Path.GetFullPath(opts.OutputDirectory)}");
            Console.WriteLine($"  Maps: {report.MapsCopied}, Prototypes: {report.PrototypeDocsKept} kept / {report.PrototypeDocsStripped} stripped ({report.PrototypeFilesWritten} files)");
            Console.WriteLine($"  Assets copied: {report.AssetFilesCopied}, Generated textures skipped: {report.GeneratedTextureFilesSkipped} ({report.SkippedGeneratedBytes / 1024.0:F1} KB), Dev files skipped: {report.DevFilesSkipped}");
            Console.WriteLine($"  Total baked Assets size: {report.TotalBytesWritten / (1024.0 * 1024.0):F2} MB");
            if (!string.IsNullOrWhiteSpace(opts.ZipOutputPath) && File.Exists(opts.ZipOutputPath))
                Console.WriteLine($"  Compressed ZIP: {Path.GetFullPath(opts.ZipOutputPath)} ({new FileInfo(opts.ZipOutputPath).Length / (1024.0 * 1024.0):F2} MB)");
            return;
        }

        // Writes the planet ground textures to a folder and exits, without opening the game.
        int bakeArg = Array.IndexOf(args, "--bake-ground");
        if (bakeArg >= 0)
        {
            string folder = bakeArg + 1 < args.Length ? args[bakeArg + 1] : Graphics.GroundTextureGenerator.Folder;
            Graphics.GroundTextureGenerator.Bake(folder);
            Console.WriteLine($"Baked ground textures to {Path.GetFullPath(folder)}");
            return;
        }

        // Writes the X-seamless PBR trim sheets (arch_village, arch_town, road_trim) to a folder and exits.
        int trimArg = Array.IndexOf(args, "--bake-trims");
        if (trimArg >= 0)
        {
            string folder = trimArg + 1 < args.Length ? args[trimArg + 1] : Graphics.TrimSheetGenerator.Folder;
            Graphics.TrimSheetGenerator.Bake(folder);
            Console.WriteLine($"Baked X-seamless trim sheets to {Path.GetFullPath(folder)}");
            return;
        }

        int winW = 1280, winH = 720;
        int sizeArg = Array.IndexOf(args, "--size");
        if (sizeArg >= 0 && sizeArg + 2 < args.Length && int.TryParse(args[sizeArg + 1], out int w) && int.TryParse(args[sizeArg + 2], out int h))
            (winW, winH) = (Math.Clamp(w, 640, 3840), Math.Clamp(h, 480, 2160));

        // GameApp owns the GLFW window, the Vulkan context and the main loop.
        using var app = new GameApp(winW, winH, gameManifest?.Title ?? "Asswipe Engine");

        // CLI screenshot mode: --screenshot <mapId> <out.png> [frames] [--wormhole-exit] [--forest] [--coast] [--overlay-colliders] [--profilers] [--debug-ground <0|1|2>]
        int shotArg = Array.IndexOf(args, "--screenshot");
        if (shotArg >= 0)
        {
            string mapId = shotArg + 1 < args.Length ? args[shotArg + 1] : "Sky";
            string outPath = shotArg + 2 < args.Length ? args[shotArg + 2] : "screenshot.png";
            int frames = shotArg + 3 < args.Length && int.TryParse(args[shotArg + 3], out int f) ? f : 45;
            bool wormholeExit = Array.IndexOf(args, "--wormhole-exit") >= 0;
            bool forest = Array.IndexOf(args, "--forest") >= 0;
            bool coast = Array.IndexOf(args, "--coast") >= 0;
            bool overlayColliders = Array.IndexOf(args, "--overlay-colliders") >= 0;
            bool profilers = Array.IndexOf(args, "--profilers") >= 0;
            uint debugGround = 0u;
            int dgArg = Array.IndexOf(args, "--debug-ground");
            if (dgArg >= 0 && dgArg + 1 < args.Length && uint.TryParse(args[dgArg + 1], out uint dg)) debugGround = dg;
            app.ConfigureScreenshot(mapId, outPath, frames, wormholeExit, debugGround, forest, overlayColliders, coast, profilers);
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

        // Data-driven animation capture suites (Assets/Prototypes/Animation/AnimCaptureSuites.yml):
        // --capture-suite <SuiteId> <outDir>
        int suiteArg = Array.IndexOf(args, "--capture-suite");
        if (suiteArg >= 0)
        {
            string suiteId = suiteArg + 1 < args.Length ? args[suiteArg + 1] : "AnimRefs";
            string outDir = suiteArg + 2 < args.Length ? args[suiteArg + 2] : suiteId.ToLowerInvariant();
            app.ConfigureAnimCapture(suiteId, outDir);
        }

        // Map Editor visual capture mode: --capture-editor <mapId> <outDir>
        int edArg = Array.IndexOf(args, "--capture-editor");
        if (edArg >= 0)
        {
            string mapId = edArg + 1 < args.Length ? args[edArg + 1] : "Solar";
            string outDir = edArg + 2 < args.Length ? args[edArg + 2] : "editor_shots";
            app.ConfigureEditorCapture(mapId, outDir);
        }

        // Clothing Workshop visual capture mode: --capture-clothing <outDir>
        int clothArg = Array.IndexOf(args, "--capture-clothing");
        if (clothArg >= 0)
        {
            string outDir = clothArg + 1 < args.Length ? args[clothArg + 1] : "clothing_shots";
            app.ConfigureClothingCapture(outDir);
        }

        // Plant Editor + in-game foliage visual capture mode: --capture-plants <outDir>
        int plantArg = Array.IndexOf(args, "--capture-plants");
        if (plantArg >= 0)
        {
            string outDir = plantArg + 1 < args.Length ? args[plantArg + 1] : "plant_shots";
            app.ConfigurePlantCapture(outDir);
        }

        // Creature Fur + Foliage Wind-Bone Overlay visual capture mode: --capture-fur-overlay <outDir>
        int furArg = Array.IndexOf(args, "--capture-fur-overlay");
        if (furArg >= 0)
        {
            string outDir = furArg + 1 < args.Length ? args[furArg + 1] : "fur_overlay_shots";
            app.ConfigureFurOverlayCapture(outDir);
        }

        // Topic Dialogue UI visual capture mode: --capture-dialogue <outDir>
        int dlgArg = Array.IndexOf(args, "--capture-dialogue");
        if (dlgArg >= 0)
        {
            string outDir = dlgArg + 1 < args.Length ? args[dlgArg + 1] : "dialogue_shots";
            app.ConfigureDialogueCapture(outDir);
        }

        app.InitializeAndRun();
    }
}
