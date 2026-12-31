using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>
/// Transfers named signal levels between machines sharing a <see cref="DataPortComponent.Channel"/> within the same
/// space (instant wired data bus, separate from <see cref="Asswipe.Shared.Systems.Power.PowerNetSystem"/>).
/// </summary>
public sealed class DataWireSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 9; // right before MachineBoardSystem (10)

    private static readonly QueryDescription Ports = new QueryDescription().WithAll<DataPortComponent, MachineHooksComponent, BoardComponent>();
    private readonly Dictionary<(int Slot, string Channel), float> _bus = new();

    public override void Update(float deltaTime)
    {
        _bus.Clear();

        // Pass 1: Senders publish their PCB net level onto the channel
        Core.World.Query(in Ports, (Entity e, ref DataPortComponent port, ref BoardComponent board) =>
        {
            if (port.Mode == DataPortMode.Receive || board.Logic == null) return;
            if (port.RequirePower && !string.IsNullOrEmpty(port.PowerNet) && board.Logic.Level(port.PowerNet) < 1f) return;
            float val = board.Logic.Level(port.Net);
            var key = (_spaces.SlotOf(e), port.Channel ?? string.Empty);
            _bus[key] = MathF.Max(_bus.GetValueOrDefault(key), val);
        });

        // Pass 2: Receivers read the channel level into their MachineHooksComponent.Gives (clearing stale latched signals)
        Core.World.Query(in Ports, (Entity e, ref DataPortComponent port, ref MachineHooksComponent hooks, ref BoardComponent board) =>
        {
            if (port.Mode == DataPortMode.Send) return;
            if (port.RequirePower && board.Logic != null && !string.IsNullOrEmpty(port.PowerNet) && board.Logic.Level(port.PowerNet) < 1f)
            {
                hooks.Gives[port.Net] = 0f;
                return;
            }
            var key = (_spaces.SlotOf(e), port.Channel ?? string.Empty);
            hooks.Gives[port.Net] = _bus.TryGetValue(key, out float val) ? val : 0f;
        });
    }
}
