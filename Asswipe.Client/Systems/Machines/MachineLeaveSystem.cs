using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;

namespace Asswipe.Client.Systems.Machines;

/// <summary>
/// Takes the local player off the machine they operate when they walk away from it. Alt while a hand holds a control zooms out to look
/// around with the hand still on it, and Alt again back in; letting go meanwhile leaves the machine (<see cref="MachineKeys"/>).
/// </summary>
public sealed class MachineLeaveSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -73; // like BoardWorkerSystem

    public override void Update(float deltaTime)
    {
        var player = LocalOperator.Find(Core.World);
        if (player == Entity.Null) return;
        ref var op = ref player.Get<MachineOperatorComponent>();
        bool away = op.Away;
        if (!MachineKeys.Look(ref op, InputActions.IsPressed(GameAction.Interact) && !Input.IsGameplayBlockedByUi))
        {
            MachineInteraction.Exit(Core.World, player);
            return;
        }
        if (Input.IsGameplayBlockedByUi) return;
        // Back in, the panel has the mouse at once: without it the hand would let go.
        if (away && !op.Away && Input.CursorMode != EngineCursorMode.Raw) Input.SetCursorMode(EngineCursorMode.Raw);
        var keys = new Vector2(InputActions.Axis(GameAction.MoveLeft, GameAction.MoveRight), InputActions.Axis(GameAction.MoveBack, GameAction.MoveForward));
        if (MachineKeys.Leaves(Core.World, player, keys)) MachineInteraction.Exit(Core.World, player);
    }
}
