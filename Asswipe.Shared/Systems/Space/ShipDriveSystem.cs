using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;

namespace Asswipe.Shared.Systems.Space;

/// <summary>Adds up what the drives aboard each ship do, from the levels their machines give them.</summary>
public sealed class ShipDriveSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;
    [Dependency] private ShipSystem _ships = default!;

    private static readonly QueryDescription Drives = new QueryDescription().WithAll<ShipDriveComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 12; // after the boards

    public override void Update(float deltaTime)
    {
        _ships.Asked.Clear();
        Core.World.Query(in Drives, (Entity e, ref ShipDriveComponent drive) =>
        {
            float share = drive.Share(PartPower.Of(e, out var machine));
            if (share == 0f || machine == Entity.Null || !machine.IsAlive()) return;
            // Consoles fitted with a PowerCable require electrical power (>= 1.0) on their board to fire ship drives.
            if (machine.Has<Asswipe.Shared.Components.Machines.MachineComponent>()
                && machine.Get<Asswipe.Shared.Components.Machines.MachineComponent>().Indicators is { } inds
                && inds.Any(id => id.Contains("PowerCable", StringComparison.OrdinalIgnoreCase))
                && machine.Has<Asswipe.Shared.Components.Machines.BoardComponent>()
                && machine.Get<Asswipe.Shared.Components.Machines.BoardComponent>().Logic is { } logic
                && logic.Level("power") < 1f)
                return;
            int slot = _spaces.SlotOf(machine);
            var (push, turn) = _ships.Asked.GetValueOrDefault(slot);
            _ships.Asked[slot] = (push + drive.Push * share, turn + drive.Turn * (share * MathF.PI / 180f));
        });
    }
}
