using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Blocks;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Pipes;
using Asswipe.Shared.Components.Power;
using Asswipe.Shared.Data.Blocks;
using Asswipe.Shared.Prototypes.Body;
using Asswipe.Shared.Systems.Pipes;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Builds a heat generator in the Station map and has two consoles use what it makes.</summary>
[Scenario("power")]
public static class PowerScenarios
{
    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += LastDelta) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Station");
        for (int i = 0; i < 10; i++) yield return null;
        var station = Entity.Null;
        C.World.Query(new QueryDescription().WithAll<PipeMapComponent>(), (Entity e) => station = e);
        Report.Check("load", playing && station != Entity.Null, sp.LastError ?? "");
        if (station == Entity.Null) yield break;

        var pipes = Sys<PipeSystem>();
        var place = station.Get<TransformComponent>();
        Entity Console(float x)
        {
            var made = C.PrototypeManager.SpawnFromPrototype("PowerConsole");
            made.Get<TransformComponent>().Position = (place.Position.ToFloat() + new Vector3(x, 1f, 1.5f)).ToDouble();
            return made;
        }
        float Reads(Entity console) => console.Has<MachineIndicatorStateComponent>() ? console.Get<MachineIndicatorStateComponent>().Levels[1] : -1f;
        string How() => $"asks for {station.Get<ShipPowerComponent>().Wanted:0.00} kW of {station.Get<ShipPowerComponent>().CouldMake:0.00}";

        var one = Console(8.5f);
        foreach (var _ in Wait(1.5f)) yield return null;
        Report.Check("dark", Reads(one) == 0f && station.Get<ShipPowerComponent>().Wanted == 1f, $"reads {Reads(one)}, {How()}");

        // A tank of hot water and one of cold water, each with a plate, and the plates side by side.
        void Side(int z, BlockSide facing, int tank, double temperature)
        {
            pipes.Place(station, new(9, 2, z), "LiquidGeneratorPlate", facing);
            pipes.Place(station, new(tank, 2, z), "LiquidTank", facing);
            var net = station.Get<PipeMapComponent>().Map.NetOf(pipes.GridOf(station).At(new(tank, 2, z), SubstanceState.Liquid))!;
            net.Add("Water", 400);
            net.Temperature = temperature;
        }
        Side(3, BlockSide.East, 10, 150);
        Side(4, BlockSide.West, 8, 20);
        foreach (var _ in Wait(3f)) yield return null;
        Report.Check("power", MathF.Abs(Reads(one) - 100f) < 0.1f, $"reads {Reads(one)}, {How()}");

        var two = Console(10.5f);
        foreach (var _ in Wait(1f)) yield return null;
        Report.Check("shared", Reads(two) is > 50f and < 80f && MathF.Abs(Reads(one) - Reads(two)) < 1f, $"read {Reads(one)} and {Reads(two)}, {How()}");

        pipes.Break(station, new(9, 2, 4), SubstanceState.Liquid);
        foreach (var _ in Wait(3f)) yield return null;
        Report.Check("broken", Reads(one) == 0f && Reads(two) == 0f, $"read {Reads(one)} and {Reads(two)}, {How()}");
        sp.Leave();
    }
}
