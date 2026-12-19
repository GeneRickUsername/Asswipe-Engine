using System.Collections;
using Asswipe.Client;
using Asswipe.Shared.Engine;
using var app = new ScenarioApp();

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

