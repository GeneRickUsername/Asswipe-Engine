using Arch.Core.Extensions;
using Silk.NET.Input;
using Asswipe.Client.Engine;
using Asswipe.Client.Engine.Actions;
using Asswipe.Client.Systems.Machines;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Machines;

namespace Asswipe.Client.Systems.Cars;

/// <summary>
/// Keyboard control-override input for the local player operating a vehicle or ship helm:
/// <list type="bullet">
/// <item><b>Steering wheel + pedals</b>: A/D turn the wheel, W/S press gas/brake while holding a control.</item>
/// <item><b>Flight joystick + helm levers (e.g. Shuttle ShipHelm)</b>: While holding a <see cref="ControlKind.Joystick"/>,
/// players can either drag it directly with the mouse/hand OR override flight controls with W/S (pitch), A/D (roll),
/// Q/E (yaw twist), Shift/Ctrl (ahead throttle lever), and Space/C (vertical heave lever).</item>
/// </list>
/// </summary>
public sealed class CarInputSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -57; // after MachineCursorSystem has dragged what is held, before MachineNetworkSystem sends it

    private static readonly QueryDescription ControlsQuery = new QueryDescription().WithAll<MachineControlComponent>();

    private Entity _wheel = Entity.Null;
    private Entity _stick = Entity.Null;
    private bool _stickKeyOverride;
    private Entity _keyLeverAhead = Entity.Null;
    private Entity _keyLeverUp = Entity.Null;

    public override void Update(float deltaTime)
    {
        var player = LocalOperator.Find(Core.World);
        if (player == Entity.Null)
        {
            _wheel = Entity.Null;
            _stick = Entity.Null;
            _stickKeyOverride = false;
            ReleaseKeyLever(ref _keyLeverAhead);
            ReleaseKeyLever(ref _keyLeverUp);
            return;
        }
        ref var op = ref player.Get<MachineOperatorComponent>();
        if (!op.Machine.IsAlive() || !op.Machine.Has<MachineComponent>()) return;
        bool keys = !Input.IsGameplayBlockedByUi && !Input.IsKeyboardCapturedByUi;
        Steer(MachineKeys.Wheel(in op), keys, deltaTime);
        DriveJoystick(op.Machine, MachineKeys.Joystick(in op), in op, keys, deltaTime);

        bool foot = keys && MachineKeys.Holds(in op) && Pedals.Foot(player) != null;
        var pedal = foot && InputActions.IsDown(GameAction.MoveBack) ? Pedals.Find(Core.World, op.Machine, PedalKind.Brake) : Entity.Null;
        if (pedal == Entity.Null && foot && InputActions.IsDown(GameAction.MoveForward)) pedal = Pedals.Find(Core.World, op.Machine, PedalKind.Gas);
        if (pedal != Entity.Null) Pedals.Press(ref op, pedal);
        else Pedals.LetGo(ref op);
    }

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

    /// <summary>
    /// Dual-mode flight joystick &amp; helm lever override: allows direct mouse/hand drag when moving the cursor,
    /// and seamlessly switches to W/S/A/D/Q/E + Shift/Ctrl/Space/C keyboard flight override whenever keys are pressed.
    /// </summary>
    private void DriveJoystick(Entity machine, Entity stick, in MachineOperatorComponent op, bool keys, float dt)
    {
        if (stick != _stick)
        {
            _stick = stick;
            _stickKeyOverride = false;
        }
        if (stick == Entity.Null)
        {
            ReleaseKeyLever(ref _keyLeverAhead);
            ReleaseKeyLever(ref _keyLeverUp);
            return;
        }

        float pitch = keys ? InputActions.Axis(GameAction.MoveBack, GameAction.MoveForward) : 0f;
        float roll = keys ? InputActions.Axis(GameAction.MoveLeft, GameAction.MoveRight) : 0f;
        float yaw = keys ? (Input.IsKeyDownRaw(Key.Q) ? 1f : 0f) - (Input.IsKeyDownRaw(Key.E) ? 1f : 0f) : 0f;

        bool mouseDragging = !op.Away && op.Grab == stick && Input.MouseDelta.LengthSquared() > 0.25f;
        bool anyFlightKey = MathF.Abs(pitch) > 1e-3f || MathF.Abs(roll) > 1e-3f || MathF.Abs(yaw) > 1e-3f;

        if (mouseDragging) _stickKeyOverride = false;
        else if (anyFlightKey || op.Away) _stickKeyOverride = true;

        if (_stickKeyOverride)
        {
            ref var ctrl = ref stick.Get<MachineControlComponent>();
            MachineKeys.StepJoystickOverride(ref ctrl, pitch, roll, yaw, dt);
        }

        // Throttle (Shift/Ctrl) & vertical heave (Space/C) lever overrides on the same helm console
        float aheadAxis = keys ? (InputActions.IsDown(GameAction.Run) ? 1f : 0f) - (InputActions.IsDown(GameAction.Crouch) ? 1f : 0f) : 0f;
        float upAxis = keys ? (InputActions.IsDown(GameAction.Jump) ? 1f : 0f) - (Input.IsKeyDownRaw(Key.C) ? 1f : 0f) : 0f;
        DriveHelmLever(machine, "ahead", aheadAxis, in op, ref _keyLeverAhead, dt);
        DriveHelmLever(machine, "up", upAxis, in op, ref _keyLeverUp, dt);
    }

    private void DriveHelmLever(Entity machine, string id, float axis, in MachineOperatorComponent op, ref Entity tracked, float dt)
    {
        if (MathF.Abs(axis) <= 1e-3f)
        {
            ReleaseKeyLever(ref tracked);
            return;
        }
        Entity lever = FindControl(machine, id);
        if (lever == Entity.Null || lever == op.Grab || lever == op.Held)
        {
            ReleaseKeyLever(ref tracked);
            return;
        }
        if (tracked != Entity.Null && tracked != lever) ReleaseKeyLever(ref tracked);
        ref var ctrl = ref lever.Get<MachineControlComponent>();
        MachineKeys.StepThrottleLever(ref ctrl, axis, dt);
        tracked = lever;
    }

    private static void ReleaseKeyLever(ref Entity tracked)
    {
        if (tracked != Entity.Null && tracked.IsAlive() && tracked.Has<MachineControlComponent>())
            tracked.Get<MachineControlComponent>().Grabbed = false;
        tracked = Entity.Null;
    }

    private Entity FindControl(Entity machine, string id)
    {
        Entity found = Entity.Null;
        Core.World.Query(in ControlsQuery, (Entity e, ref MachineControlComponent c) =>
        {
            if (found == Entity.Null && c.Machine == machine && c.Kind == ControlKind.Lever &&
                string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase))
                found = e;
        });
        return found;
    }
}
