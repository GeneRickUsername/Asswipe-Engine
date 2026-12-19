using System.Collections;
using Asswipe.Client;
using Asswipe.Shared.Engine;
using var app = new ScenarioApp();

namespace Asswipe.IntegrationTests.Scenarios;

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

