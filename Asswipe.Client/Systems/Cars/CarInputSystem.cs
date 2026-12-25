using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Machines;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;

namespace Asswipe.Client.Systems.Cars;

/// <summary>
/// The keys of the local player at a machine they can drive with: A and D turn the steering wheel they hold, W and S press the gas and
/// the brake. A wheel nobody holds goes back by its own spring.
/// </summary>
public sealed class CarInputSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -57; // after MachineCursorSystem has dragged what is held, before MachineNetworkSystem sends it

    private Entity _wheel = Entity.Null;

    public override void Update(float deltaTime)
    {
        var player = LocalOperator.Find(Core.World);
        if (player == Entity.Null) { _wheel = Entity.Null; return; }
        ref var op = ref player.Get<MachineOperatorComponent>();
        if (!op.Machine.IsAlive() || !op.Machine.Has<MachineComponent>()) return;
        bool keys = !Input.IsGameplayBlockedByUi && !Input.IsKeyboardCapturedByUi;
        Steer(Turns(op.Grab) ? op.Grab : Turns(op.Held) ? op.Held : Entity.Null, keys, deltaTime);

        bool foot = keys && Pedals.Foot(player) != null;
        var pedal = foot && InputActions.IsDown(GameAction.MoveBack) ? Pedals.Find(Core.World, op.Machine, PedalKind.Brake) : Entity.Null;
        if (pedal == Entity.Null && foot && InputActions.IsDown(GameAction.MoveForward)) pedal = Pedals.Find(Core.World, op.Machine, PedalKind.Gas);
        if (pedal != Entity.Null) Pedals.Press(ref op, pedal);
        else Pedals.LetGo(ref op);
    }

    private static bool Turns(Entity control) => control != Entity.Null && control.IsAlive() && control.Has<SteeringControlComponent>();

    /// <summary>Turns a wheel toward the side of the key, or back to the middle without one.</summary>
    private void Steer(Entity wheel, bool keys, float dt)
    {
        bool taken = wheel != _wheel;
        _wheel = wheel;
        if (wheel == Entity.Null) return;
        ref var control = ref wheel.Get<MachineControlComponent>();
        ref var steering = ref wheel.Get<SteeringControlComponent>();
        if (taken) steering.Turned = control.Value;
        float side = keys ? InputActions.Axis(GameAction.MoveLeft, GameAction.MoveRight) : 0f;
        steering.Turned = SteeringControlComponent.Toward(steering.Turned, side, control.Min, control.Max, steering.Rate * dt);
        control.Target = steering.Turned;
    }
}
