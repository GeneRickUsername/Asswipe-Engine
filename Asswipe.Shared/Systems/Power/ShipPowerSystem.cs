using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Power;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Blocks;
using Asswipe.Shared.Systems.Pipes;

namespace Asswipe.Shared.Systems.Power;

/// <summary>
/// Adds up what the <see cref="PowerCableComponent"/>s on each ship ask for, and shares out what its generators can make.
/// <see cref="PipeSystem"/> makes it. Runs where the machines are decided: on the server, or on a client that plays alone.
/// </summary>
public sealed class ShipPowerSystem : EntitySystem
{
    [Dependency] private RoomAirSystem _rooms = default!;

    /// <summary>A machine's origin is on the floor, between two cells. Its room is this far (m) up.</summary>
    private const float IntoTheRoom = 0.5f;

    private static readonly QueryDescription Cables = new QueryDescription().WithAll<PowerCableComponent, MachineIndicatorComponent>();
    private static readonly QueryDescription Ships = new QueryDescription().WithAll<ShipPowerComponent>();

    private readonly List<(Entity Cable, Entity Ship)> _connected = [];
    private readonly Dictionary<Entity, float> _wanted = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 9; // before the boards

    public override void Update(float deltaTime)
    {
        _connected.Clear();
        _wanted.Clear();
        Core.World.Query(in Cables, (Entity e, ref PowerCableComponent cable, ref MachineIndicatorComponent fitted) =>
        {
            cable.Gives = 0f;
            if (string.IsNullOrEmpty(fitted.Net) || ShipOf(fitted.Machine) is not { } ship) return;
            _connected.Add((e, ship));
            _wanted[ship] = _wanted.GetValueOrDefault(ship) + MathF.Max(0f, cable.Kilowatts);
        });
        Core.World.Query(in Ships, (Entity e, ref ShipPowerComponent power) => power.Wanted = _wanted.GetValueOrDefault(e));
        foreach (var (e, ship) in _connected)
        {
            ref var cable = ref e.Get<PowerCableComponent>();
            cable.Gives = cable.Level * ship.Get<ShipPowerComponent>().Share;
        }
    }

    /// <summary>The ship or station with power that a machine stands in.</summary>
    private Entity? ShipOf(Entity machine)
    {
        if (machine == Entity.Null || !SkeletonHierarchy.IsAlive(machine) || !machine.Has<TransformComponent>() || !Core.IsServer && machine.Has<ReplicatedTag>()) return null;
        var at = machine.Get<TransformComponent>();
        return _rooms.GridAt(at.Position + Vector3.Transform(Vector3.UnitY * IntoTheRoom, at.Rotation).ToDouble()) is { } ship && ship.Has<ShipPowerComponent>() ? ship : null;
    }
}
