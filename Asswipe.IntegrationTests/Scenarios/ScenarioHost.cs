using System.Collections;
using Asswipe.Client;
using Asswipe.Shared.Engine;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Results of a scenario run. Each check prints one <c>RESULT</c> line, which the xUnit side
/// (<see cref="ScenarioRun"/>) reads back from the child process.
/// </summary>
public static class Report
{
    public static int Fails;
    public static void Check(string id, bool ok, string detail = "")
    {
        if (!ok) Fails++;
        Console.WriteLine($"RESULT {id} {(ok ? "PASS" : "FAIL")} {detail}");
        Console.Out.Flush();
    }
    public static void Info(string text) => Console.WriteLine("  " + text);
}

/// <summary>Steps the scenario script at the start of each tick, before every game system.</summary>
public sealed class ScenarioDriverSystem : EntitySystem
{
    public static IEnumerator Script;
    public static bool Done;
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => int.MinValue;

    public override void Update(float dt)
    {
        ScenarioApp.C ??= Core;
        ScenarioApp.LastDelta = dt;
        if (Done || Script == null) return;
        bool more;
        try { more = Script.MoveNext(); }
        catch (Exception ex) { Report.Check("script", false, ex.ToString().Replace('\n', ' ')); more = false; }
        if (!more) Done = true;
    }
}

/// <summary>The game, run in-process for a scenario: a real client with its systems, assets and physics.</summary>
public sealed class ScenarioApp : GameApp
{
    public static Core C;
    public static float LastDelta;
    public ScenarioApp() : base(1280, 720) { }

    protected override void OnUpdate(float dt)
    {
        if (!ScenarioDriverSystem.Done) return;
        Console.WriteLine(Report.Fails == 0 ? "SCENARIO PASSED" : $"SCENARIO FAILED ({Report.Fails})");
        Console.Out.Flush();
        Environment.Exit(Report.Fails == 0 ? 0 : 1); // skip the engine's shutdown, which crashes without a display
    }

    public static T Sys<T>() where T : class => C.SystemRegistry.GetSystem<T>();
}

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Contains("-probe")) return Probe();
        int at = Array.IndexOf(args, "-scenario");
        string name = at >= 0 && at + 1 < args.Length ? args[at + 1] : "";
        ScenarioDriverSystem.Script = name switch
        {
            "balance" => BalanceScenarios.Run(),
            "beatdown" => BeatdownScenarios.Run(),
            "combat-pose" => CombatPoseScenarios.Run(),
            "strike-targeting" => StrikeTargetingScenarios.Run(),
            "parry" => ParryScenarios.Run(),
            "fluids" => FluidScenarios.Run(),
            "wounds" => WoundScenarios.Run(),
            "pain" => PainScenarios.Run(),
            "death" => DeathScenarios.Run(),
            "sword-belt" => SwordBeltScenarios.Run(),
            "pose-graph-weapon" => PoseGraphWeaponScenarios.Run(),
            "animation-editor-weapon" => AnimationEditorWeaponScenarios.Run(),
            "weapon-editor-model" => WeaponEditorModelScenarios.Run(),
            _ => null
        };
        if (ScenarioDriverSystem.Script == null)
        {
            Console.Error.WriteLine($"unknown scenario '{name}'");
            return 2;
        }
        using var app = new ScenarioApp();
        app.InitializeAndRun(standalone: false);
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
