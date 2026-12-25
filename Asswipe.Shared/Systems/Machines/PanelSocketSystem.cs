using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Mesh;
using Asswipe.Shared.Components.Networking;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;

namespace Asswipe.Shared.Systems.Machines;

/// <summary>
/// Gives each new machine the panel sockets of its model, and moves the panel that came with it to one of them. Only whoever
/// decides does it: clients of a server are told.
/// </summary>
public sealed class PanelSocketSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -10; // before the client has loaded the model and forgotten which it was

    private static readonly QueryDescription Machines = new QueryDescription().WithAll<MachineComponent>();
    private readonly List<Entity> _scratch = new();

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Machines, (Entity e) =>
        {
            if ((Core.IsServer || !e.Has<ReplicatedTag>()) && !(e.Has<PanelSocketsComponent>() && e.Get<PanelSocketsComponent>().Placed)) _scratch.Add(e);
        });
        foreach (var machine in _scratch)
        {
            var made = new PanelSocketsComponent { Sockets = Find(machine), Placed = true };
            if (!machine.Has<PanelSocketsComponent>()) AddComponent(machine, made);
            else
            {
                machine.Set(made);
                DirtyReliable<PanelSocketsComponent>(machine);
            }
        }
    }

    private List<PanelSocket> Find(Entity machine)
    {
        var sockets = new List<PanelSocket>(PanelSockets.Of(machine)); // written down
        if (sockets.Count == 0 && machine.Has<LoadMeshComponent>() && machine.Get<LoadMeshComponent>() is { MeshPath.Length: > 0 } model)
            foreach (var socket in ModelPanelSockets.Of(model.MeshPath)) sockets.Add(socket with { Center = socket.Center + model.Offset });

        if (!machine.Has<BoardBayComponent>())
        {
            // A built machine whose model has none can take one where it always could.
            if (sockets.Count == 0 && machine.Has<MachineShellComponent>()) sockets.Add(new PanelSocket { Center = machine.Get<MachineShellComponent>().Bay });
            return sockets;
        }
        ref var bay = ref machine.Get<BoardBayComponent>();
        // Without any in the model, the panel's own place is one, so that it can be put back there.
        if (sockets.Count == 0) sockets.Add(new PanelSocket { Name = bay.Socket ?? string.Empty, Center = bay.Center, Normal = bay.Normal, Up = bay.Up });
        else
        {
            string wanted = bay.Socket ?? string.Empty;
            int at = wanted.Length == 0 ? 0 : sockets.FindIndex(s => s.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (at < 0) LogWarning($"No panel socket '{wanted}' in the model of machine #{machine.Id}: its panel stays where it is.");
            else
            {
                PanelSockets.Place(ref bay, sockets[at]);
                DirtyReliable<BoardBayComponent>(machine);
            }
        }
        return sockets;
    }
}
