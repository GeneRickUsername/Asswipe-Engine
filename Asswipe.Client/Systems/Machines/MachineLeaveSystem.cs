using System.Numerics;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;

namespace Asswipe.Client.Systems.Machines;

/// <summary>Takes the local player off the machine they operate when they walk away from it (<see cref="MachineKeys"/>).</summary>
public sealed class MachineLeaveSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -73; // like BoardWorkerSystem

    public override void Update(float deltaTime)
    {
        var player = LocalOperator.Find(Core.World);
        if (player == Entity.Null || Input.IsGameplayBlockedByUi) return;
        var keys = new Vector2(InputActions.Axis(GameAction.MoveLeft, GameAction.MoveRight), InputActions.Axis(GameAction.MoveBack, GameAction.MoveForward));
        if (MachineKeys.Leaves(Core.World, player, keys)) MachineInteraction.Exit(Core.World, player);
    }
}
