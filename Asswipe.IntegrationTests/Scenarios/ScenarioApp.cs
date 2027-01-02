using System.Runtime.InteropServices;
using Asswipe.Client;
using Asswipe.Engine;
using Asswipe.Shared.Engine;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>The game, run in-process for a scenario: a real client with its systems, assets and physics.</summary>
public sealed class ScenarioApp : GameApp
{
    public static Core C;
    public static float LastDelta;
    /// <summary>When true, runs the full Vulkan render/present pass each tick; when false, skips GPU rendering after initial warmup.</summary>
    public static bool RenderFrames;
    private int _ticks;

    /// <param name="small">A tiny window, for a scenario that looks at no pixel: a machine without a graphics card gets through it far sooner.</param>
    /// <param name="renders">Whether this scenario needs live Vulkan rendering each tick.</param>
    public ScenarioApp(bool small = false, bool renders = false)
        : base(!renders ? 160 : (small ? 320 : 1280), !renders ? 90 : (small ? 180 : 720))
    {
        RenderFrames = renders;
        Asswipe.Client.Engine.Input.AllowCursorCapture = false;
    }

    protected override bool CapFrameRate => false;
    protected override float? FixedFrameDelta => 1f / 60f;
    protected override bool SkipRenderThisFrame => _ticks > 1 && !RenderFrames;

    protected override void OnUpdate(float dt)
    {
        _ticks++;
        if (!ScenarioDriverSystem.Done) return;
        Vulkan?.SavePipelineCache();
        Console.WriteLine(Report.Fails == 0 ? "SCENARIO PASSED" : $"SCENARIO FAILED ({Report.Fails})");
        Console.Out.Flush();
        Console.Error.Flush();
        FastExit(Report.Fails == 0 ? 0 : 1);
    }

    /// <summary>
    /// Exits immediately without running native CRT atexit handlers (OpenAL/Vulkan/GLFW threads can trigger
    /// STATUS_STACK_BUFFER_OVERRUN + multi-second Windows Error Reporting dumps during Environment.Exit).
    /// </summary>
    internal static void FastExit(int code)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                TerminateProcess(GetCurrentProcess(), (uint)code);
            else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                PosixExit(code);
        }
        catch { /* fall through */ }
        Environment.Exit(code);
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("libc", EntryPoint = "_exit")]
    private static extern void PosixExit(int status);

    public static T Sys<T>() where T : class => C.SystemRegistry.GetSystem<T>();
}

