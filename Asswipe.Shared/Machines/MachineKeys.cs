using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.Movement;

namespace Asswipe.Shared.Machines;

/// <summary>
/// What the move keys are for at a machine. While a hand holds part of it, the keys it is driven with (A and D for a steering wheel,
/// W/S/A/D/Q/E for a flight joystick, W and S where it has pedals) belong to it and override movement. Any other move key walks away
/// from it. The look key zooms out meanwhile, and lets go the next time.
/// </summary>
public static class MachineKeys
{
    /// <summary>A hand, the active one or the other, holds a control.</summary>
    public static bool Holds(in MachineOperatorComponent op) => IsControl(op.Grab) || IsControl(op.Held);

    /// <summary>The steering wheel a hand holds, or <see cref="Entity.Null"/>.</summary>
    public static Entity Wheel(in MachineOperatorComponent op) => Turns(op.Grab) ? op.Grab : Turns(op.Held) ? op.Held : Entity.Null;

    /// <summary>The 3-axis joystick a hand holds (in either the active or parked hand), or <see cref="Entity.Null"/>.</summary>
    public static Entity Joystick(in MachineOperatorComponent op) => IsStick(op.Grab) ? op.Grab : IsStick(op.Held) ? op.Held : Entity.Null;

    /// <summary>True when a hand holds a steering wheel or flight joystick that overrides movement keys.</summary>
    public static bool OverridesMovement(in MachineOperatorComponent op) => Wheel(in op) != Entity.Null || Joystick(in op) != Entity.Null;

    /// <summary>The move keys mean to walk away: one was pressed anew that the machine has no use for, and the body is free to walk.</summary>
    /// <param name="keys">Right (1) or left (-1), and ahead (1) or back (-1).</param>
    public static bool Leaves(World world, Entity character, Vector2 keys)
    {
        ref var op = ref character.Get<MachineOperatorComponent>();
        bool stick = Joystick(in op) != Entity.Null;
        bool side = Fresh(ref op.SideUp, keys.X != 0f, Wheel(in op) != Entity.Null || stick);
        bool ahead = Fresh(ref op.AheadUp, keys.Y != 0f, stick || (Holds(in op) && HasPedals(world, op.Machine)));
        return (side || ahead) && !character.Has<HeldInPlaceComponent>();
    }

    /// <summary>
    /// Drives a 3-axis <see cref="ControlKind.Joystick"/> from keyboard control-override axes
    /// (<paramref name="pitchAxis"/>: W/S, <paramref name="rollAxis"/>: A/D, <paramref name="yawAxis"/>: Q/E).
    /// Smoothly slews targets toward deflection limits while pressed and re-centers to rest when released.
    /// </summary>
    public static void StepJoystickOverride(ref MachineControlComponent control, float pitchAxis, float rollAxis, float yawAxis, float dt, float rateDegPerSec = 140f)
    {
        float step = MathF.Max(0f, dt) * rateDegPerSec;
        float pitchGoal = pitchAxis > 0f ? control.Max * pitchAxis : pitchAxis < 0f ? -control.Min * pitchAxis : control.Rest;
        if (pitchAxis < 0f) pitchGoal = control.Min * (-pitchAxis);
        float rollGoal = rollAxis > 0f ? control.RollMax * rollAxis : rollAxis < 0f ? control.RollMin * (-rollAxis) : 0f;
        float yawGoal = yawAxis > 0f ? control.TwistMax * yawAxis : yawAxis < 0f ? control.TwistMin * (-yawAxis) : 0f;

        control.Target = Math.Clamp(MoveToward(control.Target, pitchGoal, step), control.Min, control.Max);
        control.RollTarget = Math.Clamp(MoveToward(control.RollTarget, rollGoal, step), control.RollMin, control.RollMax);
        control.TwistTarget = Math.Clamp(MoveToward(control.TwistTarget, yawGoal, step), control.TwistMin, control.TwistMax);
        control.Grabbed = true;
    }

    /// <summary>Steps a non-centering throttle/heave lever incrementally from keyboard input (holds position when released).</summary>
    public static void StepThrottleLever(ref MachineControlComponent control, float axis, float dt, float rateDegPerSec = 55f)
    {
        if (MathF.Abs(axis) <= 1e-4f) return;
        float next = Math.Clamp(control.Value + axis * rateDegPerSec * MathF.Max(0f, dt), control.Min, control.Max);
        control.Target = next;
        control.Grabbed = true;
    }

    /// <summary>Zooms out while a hand holds a control. False when that ends by the key again, or with nothing in hand any more: it leaves the machine.</summary>
    /// <param name="pressed">The key for it was pressed.</param>
    public static bool Look(ref MachineOperatorComponent op, bool pressed)
    {
        bool holds = Holds(in op);
        if (op.Away) return holds && !pressed;
        op.Away = pressed && holds;
        return true;
    }

    private static float MoveToward(float current, float target, float maxDelta)
    {
        float diff = target - current;
        if (MathF.Abs(diff) <= maxDelta) return target;
        return current + MathF.Sign(diff) * maxDelta;
    }

    private static bool Fresh(ref bool up, bool down, bool used)
    {
        if (!down) up = true;
        else if (used) up = false;
        return down && up;
    }

    private static bool HasPedals(World world, Entity machine) =>
        Pedals.Find(world, machine, PedalKind.Gas) != Entity.Null || Pedals.Find(world, machine, PedalKind.Brake) != Entity.Null;

    private static bool IsControl(Entity e) => e != Entity.Null && e.IsAlive() && e.Has<MachineControlComponent>();
    private static bool Turns(Entity e) => IsControl(e) && e.Has<SteeringControlComponent>();
    private static bool IsStick(Entity e) => IsControl(e) && e.Get<MachineControlComponent>().Kind == ControlKind.Joystick;
}
