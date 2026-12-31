using System.Collections;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Client.Systems.Weapons;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Inventory;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>
/// Restart map in the Arena: an entity placed from the console and a weapon dropped on the floor are both gone after the
/// restart. Every check prints a RESULT line (see <see cref="MapRestartTests"/>).
/// </summary>
[Scenario("map-restart")]
public static class MapRestartScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static int Count<T>()
    {
        int n = 0;
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<T>(), (Entity _) => n++);
        return n;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.Play("Arena");
        Report.Check("arena", playing, sp.LastError ?? "");
        if (!playing) yield break;
        for (int i = 0; i < 120; i++) yield return null;

        var lights = new List<Entity>();
        var query = new QueryDescription().WithAll<TransformComponent>();
        ScenarioApp.C.World.Query(in query, (Entity e) => lights.Add(e));
        Sys<DevConsoleSystem>().Execute("spawn Light 0 3 0");
        var spawned = new List<Entity>();
        ScenarioApp.C.World.Query(in query, (Entity e) => { if (!lights.Contains(e)) spawned.Add(e); });
        Report.Check("placed", spawned.Count > 0, $"{spawned.Count} new entities");

        var player = sp.PlayerEntity;
        var wield = Sys<WieldSystem>();
        var hands = Sys<HandsSystem>();
        wield.GiveWeapon(player, "Sword");
        var sword = HandsSystem.Held(HandsSystem.Active(player));
        bool dropped = sword != Entity.Null && hands.LetGo(player, sword);
        if (dropped && !sword.Has<FloorItemComponent>()) sword.Add(new FloorItemComponent());
        Report.Check("dropped", dropped && Count<FloorItemComponent>() >= 1, $"{Count<FloorItemComponent>()} floor items");

        sp.Play("Arena");
        for (int i = 0; i < 120; i++) yield return null;
        Report.Check("restart.placed-gone", spawned.All(e => !e.IsAlive()), $"{spawned.Count(e => e.IsAlive())} still alive");
        Report.Check("restart.dropped-gone", !sword.IsAlive() && Count<FloorItemComponent>() == 0, $"{Count<FloorItemComponent>()} floor items");
    }
}
