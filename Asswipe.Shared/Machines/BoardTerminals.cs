using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Power;

namespace Asswipe.Shared.Machines;

/// <summary>The nets a machine's doodads bring to its board: one hook each.</summary>
public static class BoardTerminals
{
    private static readonly QueryDescription Outputs = new QueryDescription().WithAll<MachineControlComponent, DoodadOutputComponent>();
    private static readonly QueryDescription Readers = new QueryDescription().WithAll<MachineControlComponent, MachineSlotComponent>();
    private static readonly QueryDescription Indicators = new QueryDescription().WithAll<MachineIndicatorComponent>();

    public static (List<string> Sources, List<string> Sinks) Of(World world, Entity machine)
    {
        var sources = new SortedSet<string>(StringComparer.Ordinal);
        var sinks = new SortedSet<string>(StringComparer.Ordinal);
        world.Query(in Outputs, (ref MachineControlComponent c, ref DoodadOutputComponent o) =>
        {
            if (c.Machine == machine && !string.IsNullOrEmpty(o.Pin)) sources.Add(o.Pin);
        });
        world.Query(in Readers, (ref MachineControlComponent c, ref MachineSlotComponent s) =>
        {
            if (c.Machine == machine && !string.IsNullOrEmpty(s.Pin)) sources.Add(s.Pin);
        });
        world.Query(in Indicators, (Entity e, ref MachineIndicatorComponent i) =>
        {
            if (i.Machine == machine && !string.IsNullOrEmpty(i.Net)) (e.Has<PowerCableComponent>() ? sources : sinks).Add(i.Net);
            if (i.Machine != machine || !e.Has<PageScreenComponent>()) return;
            var screen = e.Get<PageScreenComponent>();
            foreach (var net in screen.Values) if (screen.On(net) is { Length: > 0 } value) sinks.Add(value);
            if (screen.On(screen.Touch) is { Length: > 0 } touch) sources.Add(touch);
            if (screen.On(screen.Keys) is { Length: > 0 } keys) sources.Add(keys);
        });
        if (machine.Has<MachineHooksComponent>())
        {
            sources.UnionWith(machine.Get<MachineHooksComponent>().Gives.Keys);
            sinks.UnionWith(machine.Get<MachineHooksComponent>().Takes);
        }
        return (sources.ToList(), sinks.ToList());
    }
}
