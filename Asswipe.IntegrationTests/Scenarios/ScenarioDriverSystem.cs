using System.Collections;
using Asswipe.Client;
using Asswipe.Shared.Engine;
using var app = new ScenarioApp();

namespace Asswipe.IntegrationTests.Scenarios;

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

