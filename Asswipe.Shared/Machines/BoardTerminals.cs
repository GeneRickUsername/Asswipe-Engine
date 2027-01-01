using Arch.Core.Extensions;
using Asswipe.Shared.Components.Cars;
using Asswipe.Shared.Components.Economy;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Power;

namespace Asswipe.Shared.Machines;

/// <summary>The nets a machine's doodads bring to its board: one hook each.</summary>
public static class BoardTerminals
{
    private static readonly QueryDescription Outputs = new QueryDescription().WithAll<MachineControlComponent, DoodadOutputComponent>();
    private static readonly QueryDescription Readers = new QueryDescription().WithAll<MachineControlComponent, MachineSlotComponent>();
    private static readonly QueryDescription Keyboards = new QueryDescription().WithAll<MachineControlComponent, KeyboardComponent>();
    private static readonly QueryDescription Coins = new QueryDescription().WithAll<MachineControlComponent, CoinHolderComponent>();
    private static readonly QueryDescription Boxes = new QueryDescription().WithAll<MachineControlComponent, CashBoxComponent>();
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
        world.Query(in Keyboards, (ref MachineControlComponent c, ref KeyboardComponent k) =>
        {
            if (c.Machine == machine && !string.IsNullOrEmpty(k.Pin)) sources.Add(k.Pin);
        });
        world.Query(in Coins, (ref MachineControlComponent c, ref CoinHolderComponent h) =>
        {
            if (c.Machine != machine) return;
            if (h.On(h.Pin) is { Length: > 0 } pin) sources.Add(pin);
            if (h.On(h.Take) is { Length: > 0 } take) sinks.Add(take);
        });
        world.Query(in Boxes, (ref MachineControlComponent c, ref CashBoxComponent b) =>
        {
            if (c.Machine == machine && b.UnlockHook is { Length: > 0 } unlock) sinks.Add(unlock);
        });
        world.Query(in Indicators, (Entity e, ref MachineIndicatorComponent i) =>
        {
            if (i.Machine == machine && !string.IsNullOrEmpty(i.Net)) (e.Has<PowerCableComponent>() || e.Has<BatterySlotComponent>() ? sources : sinks).Add(i.Net);
            if (i.Machine == machine && e.Has<CarPlugComponent>())
            {
                var plug = e.Get<CarPlugComponent>();
                sinks.UnionWith(plug.Takes.Select(plug.On).Where(n => n.Length > 0));
                sources.UnionWith(plug.Gives.Select(g => plug.On(g.Net)).Where(n => n.Length > 0));
            }
            if (i.Machine != machine || !e.Has<PageScreenComponent>()) return;
            var screen = e.Get<PageScreenComponent>();
            if (screen.On(screen.Mouse) is { Length: > 0 } mouse) sources.Add(mouse);
            if (screen.On(screen.Keys) is { Length: > 0 } keys) sources.Add(keys);
        });
        if (machine.Has<BoardBayComponent>() && machine.Get<BoardBayComponent>().IntegrityHook is { Length: > 0 } integrity) sources.Add(integrity);
        if (machine.Has<MachineHooksComponent>())
        {
            sources.UnionWith(machine.Get<MachineHooksComponent>().Gives.Keys);
            sinks.UnionWith(machine.Get<MachineHooksComponent>().Takes);
        }
        return (sources.ToList(), sinks.ToList());
    }
}
