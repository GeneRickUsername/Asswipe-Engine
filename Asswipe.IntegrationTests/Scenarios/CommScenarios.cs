using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Audio;
using Asswipe.Client.Systems.Combat;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Maps;
using Asswipe.Shared.Systems.Audio;
using Asswipe.Shared.Systems.Space;
using Silk.NET.Input;
using Silk.NET.Maths;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Turns the dials of the comm consoles on the Dock map and in its shuttle, puts on a headset, and takes the air away.</summary>
[Scenario("comm")]
public static class CommScenarios
{
    static T Sys<T>() where T : class => ScenarioApp.Sys<T>();

    static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += ScenarioApp.LastDelta) yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Dock");
        for (int i = 0; i < 10; i++) yield return null;
        var player = sp.PlayerEntity;
        var (spaces, comms) = (Sys<SpaceSystem>(), Sys<CommSystem>());
        var dials = new List<Entity>();
        ScenarioApp.C.World.Query(new QueryDescription().WithAll<MachineControlComponent>(), (Entity e, ref MachineControlComponent c) => { if (c.Id == "channel") dials.Add(e); });
        Entity Machine(Entity dial) => dial.Get<MachineControlComponent>().Machine;
        var here = dials.Find(d => spaces.SlotOf(Machine(d)) == 0);
        var aboard = dials.Find(d => spaces.SlotOf(Machine(d)) != 0);
        Report.Check("load", playing && player.IsAlive() && dials.Count == 2, $"{dials.Count} dials. {sp.LastError}");
        if (dials.Count != 2) yield break;

        // The dials start on channel 1.
        foreach (var _ in Wait(1f)) yield return null;
        var by = Machine(here).Get<TransformComponent>().Position + new Vector3D<double>(0, 1.6, 1.0);
        string Who(Vector3D<double> from) => string.Join(" ", comms.Answering(player, from).Select(u => $"{(u.Worn ? "headset" : u.Holder == Machine(aboard) ? "shuttle" : "dock")}:{u.Channel}"));
        string near = Who(by), far = Who(by + new Vector3D<double>(0, 0, 8));
        Report.Check("console", near == "shuttle:1" && far == "", $"said by [{near}] from beside the console, by [{far}] from 8 m further");

        foreach (var _ in Wait(0.5f)) { aboard.Get<MachineControlComponent>().Value = 90f; yield return null; }
        string other = Who(by);
        foreach (var _ in Wait(0.5f)) { here.Get<MachineControlComponent>().Value = 90f; aboard.Get<MachineControlComponent>().Value = 90f; yield return null; }
        string same = Who(by);
        Report.Check("channel", other == "" && same == "shuttle:3", $"[{other}] with one of them on 3, [{same}] with both");

        // One step of the key is one channel.
        Sys<ArmorPieceSystem>().Equip(player, "CommHeadset");
        for (int i = 0; i < 3; i++) yield return null;
        for (int press = 0; press < 2; press++)
        {
            Input.InjectKey(Key.O, true);
            yield return null;
            Input.InjectKey(Key.O, false);
            for (int i = 0; i < 2; i++) yield return null;
        }
        foreach (var _ in Wait(0.3f)) yield return null;
        var head = player.Get<TransformComponent>().Position + new Vector3D<double>(0, 1.6, 0);
        var heard = Who(head).Split(' ').Order().ToArray();
        Report.Check("headset", Sys<CommTuneSystem>().Channel == 3 && heard.SequenceEqual(["dock:3", "shuttle:3"]), $"on {Sys<CommTuneSystem>().Channel}, said by [{string.Join(' ', heard)}]");

        var air = Sys<SoundAirSystem>();
        var feet = player.Get<TransformComponent>().Position.ToFloat();
        float before = air.Share((feet + new Vector3(5, 1, 0)).ToDouble());
        spaces.EntityOf(0).Get<MapInfoComponent>().AirPressure = 0f;
        for (int i = 0; i < 2; i++) yield return null;
        float after = air.Share((feet + new Vector3(5, 1, 0)).ToDouble()), own = air.Share((feet + Vector3.UnitY).ToDouble());
        string silent = Who(head);
        bool apart = double.IsInfinity(comms.Apart(by, by + new Vector3D<double>(0, 0, 2), 40));
        Report.Check("vacuum", before == 1f && after == 0f && own == 1f && apart && silent.Contains("shuttle:3"),
            $"5 m away {before} before and {after} after, their own {own}. The headset still reaches [{silent}]");
    }
}
