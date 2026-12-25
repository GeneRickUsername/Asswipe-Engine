using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Combat;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Systems;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Keeps a character at the board bay it works on: facing it, down at its height, not walking or fighting. A move key, a
/// jump or a roll makes it leave. It is all input, so a server needs to know nothing of it.
/// </summary>
public sealed class BoardWorkerSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -73; // like MachineApproachSystem

    private static readonly QueryDescription Workers = new QueryDescription().WithAll<BoardWorkerComponent>();
    private readonly List<Entity> _scratch = new();

    public void Leave(Entity character)
    {
        if (character.IsAlive() && character.Has<BoardWorkerComponent>()) RemoveComponent<BoardWorkerComponent>(character);
    }

    public override void Update(float deltaTime)
    {
        _scratch.Clear();
        Core.World.Query(in Workers, (Entity e) => _scratch.Add(e));
        foreach (var e in _scratch)
            if (!Work(e, deltaTime)) Leave(e);
    }

    private bool Work(Entity e, float dt)
    {
        ref var worker = ref e.Get<BoardWorkerComponent>();
        var machine = worker.Machine;
        if (!machine.IsAlive() || !machine.Has<BoardBayComponent>() || e.Has<MachineOperatorComponent>() || !ActRules.CanAct(e) ||
            !BoardToolSystem.InReach(e, machine, Vector2.Zero)) return false;
        if (!e.Has<CombatMovementComponent>()) return true;

        ref var intent = ref e.Get<CombatMovementComponent>().Intent;
        bool keys = intent.Move != Vector2.Zero;
        if (intent.Jump || intent.Roll || keys && worker.KeysUp) return false;
        worker.KeysUp |= !keys;

        MachineInteractionSystem.Hold(e);
        if (e.Has<HeldInPlaceComponent>()) return true;
        var bay = BoardBays.FrameOf(machine.Get<TransformComponent>(), machine.Get<BoardBayComponent>());
        MachineInteractionSystem.Face(e, bay.Center, MachineStand.Spot(Core.World, machine, board: true).Front, dt);
        intent.FaceLook = true;
        intent.Stoop = WorkStance.StoopFor(e, bay.Center);
        return true;
    }
}
