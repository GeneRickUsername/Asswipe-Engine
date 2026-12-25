using System.Collections;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.UI;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Furniture;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems.Furniture;
using Silk.NET.Maths;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Goes back to the main menu while sitting in a chair of the map, and in the one of a buggy that was put there.</summary>
[Scenario("leave-seated", Small = true)]
public static class LeaveSeatedScenarios
{
    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += LastDelta) yield return null;
    }

    /// <summary>All that is somewhere, but for the sky, which is always there.</summary>
    static HashSet<Entity> Things()
    {
        var all = new HashSet<Entity>();
        C.World.Query(new QueryDescription().WithAll<TransformComponent>().WithNone<WidgetComponent, StarSkyComponent>(), (Entity e) => all.Add(e));
        return all;
    }

    static int Count<T>() => C.World.CountEntities(new QueryDescription().WithAll<T>());

    static string Name(Entity e) => string.Join("+", e.GetAllComponents().Select(c => c?.GetType().Name.Replace("Component", "")));

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        foreach (bool buggy in new[] { false, true })
        {
            string id = buggy ? "buggy" : "chair";
            sp.Play("Arena");
            foreach (var _ in Wait(0.5f)) yield return null;
            var known = Things();
            if (buggy) Sys<SpawnMenuSystem>().Put("Buggy", new Vector3D<double>(14, 0.1, -1.5));
            foreach (var _ in Wait(1f)) yield return null;
            var chair = Entity.Null;
            C.World.Query(new QueryDescription().WithAll<ChairComponent>(), (Entity e) => { if (known.Contains(e) != buggy) chair = e; });
            var player = sp.PlayerEntity;
            if (chair != Entity.Null)
            {
                var at = chair.Get<TransformComponent>().Position;
                player.Get<TransformComponent>().Position = at + new Vector3D<double>(0, 0.4, 0);
                Report.Check(id + ".sit", Sys<ChairSystem>().Sit(player, chair) is null, "");
            }
            else Report.Check(id + ".sit", false, "no chair");
            foreach (var _ in Wait(1.5f)) yield return null;
            if (buggy)
            {
                // At its console there is a cursor as well.
                var console = Entity.Null;
                C.World.Query(new QueryDescription().WithAll<MachineComponent, TransformComponent>(), (Entity e) => { if (!known.Contains(e)) console = e; });
                MachineInteraction.TryEnter(C.World, player, console, out string refused);
                foreach (var _ in Wait(1f)) yield return null;
                Report.Check("buggy.car", Count<CarComponent>() == 1 && player.Has<MachineOperatorComponent>(), $"{Count<CarComponent>()} cars; {refused}");
            }

            sp.Leave();
            foreach (var _ in Wait(0.5f)) yield return null;
            var left = Things();
            Report.Check(id + ".leave", left.Count == 0 && Count<CarComponent>() == 0, $"{left.Count} things left: {string.Join(" | ", left.Select(Name))}");
        }
    }
}
