using Asswipe.Client;
using Asswipe.Shared.Engine;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>The game, run in-process for a scenario: a real client with its systems, assets and physics.</summary>
public sealed class ScenarioApp : GameApp
{
    public static Core C;
    public static float LastDelta;
    /// <param name="small">A tiny window, for a scenario that looks at no pixel: a machine without a graphics card gets through it far sooner.</param>
    public ScenarioApp(bool small = false) : base(small ? 320 : 1280, small ? 180 : 720) { }

    protected override void OnUpdate(float dt)
    {
        if (!ScenarioDriverSystem.Done) return;
        Console.WriteLine(Report.Fails == 0 ? "SCENARIO PASSED" : $"SCENARIO FAILED ({Report.Fails})");
        Console.Out.Flush();
        Environment.Exit(Report.Fails == 0 ? 0 : 1); // skip the engine's shutdown, which crashes without a display
    }

    public static T Sys<T>() where T : class => C.SystemRegistry.GetSystem<T>();
}

