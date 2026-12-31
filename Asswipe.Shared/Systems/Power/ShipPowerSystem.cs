using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Components.Power;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Systems.Space;

namespace Asswipe.Shared.Systems.Power;

/// <summary>
/// Adds up what the <see cref="PowerCableComponent"/>s on each craft/ship space ask for and shares out generator supply.
/// </summary>
public sealed class ShipPowerSystem : EntitySystem
{
    [Dependency] private SpaceSystem _spaces = default!;

    private static readonly QueryDescription Cables = new QueryDescription().WithAll<PowerCableComponent, MachineIndicatorComponent>();
    private static readonly QueryDescription Ships = new QueryDescription().WithAll<ShipPowerComponent>();

    private readonly List<(Entity Cable, Entity Ship)> _connected = [];
    private readonly Dictionary<Entity, float> _wanted = [];
    private readonly Dictionary<int, Entity> _shipBySlot = [];

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => 7;

    public override void Update(float deltaTime)
    {
        _connected.Clear();
        _wanted.Clear();
        _shipBySlot.Clear();
        Core.World.Query(in Ships, (Entity e) => _shipBySlot[_spaces.SlotOf(e)] = e);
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

    private Entity? ShipOf(Entity machine)
    {
        if (machine == Entity.Null || !SkeletonHierarchy.IsAlive(machine) || !machine.Has<TransformComponent>() || (!Core.IsServer && machine.Has<ReplicatedTag>())) return null;
        return _shipBySlot.TryGetValue(_spaces.SlotOf(machine), out var ship) ? ship : null;
    }
}
