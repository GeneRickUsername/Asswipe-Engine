using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Systems;

/// <summary>Spawns each machine's controls once, and despawns controls whose machine is gone.</summary>
public sealed class MachineControlSpawnSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    private static readonly QueryDescription Machines = new QueryDescription().WithAll<MachineComponent>();
    private static readonly QueryDescription Controls = new QueryDescription().WithAll<MachineControlComponent>();
    private readonly List<Entity> _scratch = new();

    public override void RegisterSystem() { }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Machines, (Entity e) => { if (!e.Get<MachineComponent>().ControlsSpawned) _scratch.Add(e); });
        foreach (var machine in _scratch)
        {
            machine.Get<MachineComponent>().ControlsSpawned = true;
            int index = -1;
            foreach (var id in machine.Get<MachineComponent>().Controls ?? new List<string>())
            {
                index++;
                var control = Proto.SpawnFromPrototype(id);
                if (!Core.World.IsAlive(control) || !control.Has<MachineControlComponent>())
                {
                    LogWarning($"Machine #{machine.Id}: '{id}' is not a control prototype.");
                    continue;
                }
                control.Get<MachineControlComponent>().Machine = machine;
                control.Get<MachineControlComponent>().Index = index;
            }
        }

        // Only controls a machine spawned: a free-standing one (Entity.Null) is left alone.
        _scratch.Clear();
        Core.World.Query(in Controls, (Entity e) =>
        {
            var owner = e.Get<MachineControlComponent>().Machine;
            if (owner != Entity.Null && (!owner.IsAlive() || !owner.Has<MachineComponent>())) _scratch.Add(e);
        });
        foreach (var e in _scratch) DespawnEntity(e);
    }
}
