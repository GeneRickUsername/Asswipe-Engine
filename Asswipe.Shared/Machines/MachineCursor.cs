using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Machines;

namespace Asswipe.Shared.Machines;

/// <summary>
/// The operator's cursor: it slides over the machine's panel, picks the control seen under it, and while one is held
/// turns cursor travel into the value the hand wants. Pure but for the control it holds.
/// See machine-interaction/DESIGN.md section 8.
/// </summary>
public static class MachineCursor
{
    /// <summary>Panel metres per pixel of mouse travel.</summary>
    public const float Sensitivity = 0.0012f;
    /// <summary>A knob's angle is not read this close to its middle (m).</summary>
    public const float KnobDeadZone = 0.012f;

    /// <summary>Moves by a mouse delta in pixels (screen Y is down) and keeps the cursor on the panel.</summary>
    public static Vector2 Move(Vector2 cursor, Vector2 mouse, Vector2 halfSize) =>
        Vector2.Clamp(cursor + new Vector2(mouse.X, -mouse.Y) * Sensitivity, -halfSize, halfSize);

    public static Vector3D<double> SurfacePoint(in TransformComponent t, in MachineComponent m, Vector2 cursor)
    {
        var (anchor, _, right, up, _) = MachineView.Panel(in t, in m);
        return anchor + (right * cursor.X + up * cursor.Y).ToDouble();
    }

    /// <summary>
    /// How near the line of sight (from the eye through the cursor) passes to a control's grip, or infinity when it
    /// misses: what is picked is what the cursor is seen over, even for a lever standing proud of the panel.
    /// </summary>
    public static float Miss(in Vector3D<double> eye, in Vector3D<double> surface, in Vector3D<double> grip, float radius)
    {
        Vector3 ray = (surface - eye).ToFloat();
        if (ray.LengthSquared() < 1e-8f) return float.PositiveInfinity;
        float miss = Vector3.Cross(Vector3.Normalize(ray), (grip - eye).ToFloat()).Length();
        return miss <= radius ? miss : float.PositiveInfinity;
    }

    /// <summary>Takes hold of a control where the cursor is.</summary>
    public static void Begin(ref MachineOperatorComponent op, Entity control, ref MachineControlComponent c, in TransformComponent t, in MachineComponent m)
    {
        // Taken over from the other hand.
        if (control != Entity.Null && op.Held == control) (op.Held, op.HeldHand) = (Entity.Null, Entity.Null);
        Attach(ref op, control, in c, c.Value, in t, in m);
        c.Grabbed = true;
        // A button goes down as soon as it is taken; a switch flips to its other end.
        c.Target = c.Kind switch
        {
            ControlKind.Button => c.Max,
            ControlKind.Switch => c.Latching || c.Value < (c.Min + c.Max) * 0.5f ? c.Max : c.Min,
            _ => c.Value,
        };
        if (c.Kind == ControlKind.Joystick)
        {
            c.RollTarget = c.RollValue;
            c.TwistTarget = c.TwistValue;
        }
    }

    /// <summary>Measures the drag from where the cursor is now, with the control at a value.</summary>
    private static void Attach(ref MachineOperatorComponent op, Entity control, in MachineControlComponent c, float value, in TransformComponent t, in MachineComponent m)
    {
        op.Grab = control;
        op.GrabCursor = op.Cursor;
        op.GrabValue = value;
        op.GrabTurn = 0f;
        op.GrabAngle = Angle(op.Cursor, PanelPoint(in t, in m, c.Pivot));
    }

    /// <summary>
    /// The active hand changed: the hand that was active keeps what it holds, held as it is, and one that was left holding
    /// something has it under the cursor again.
    /// </summary>
    public static void SwitchHand(ref MachineOperatorComponent op, Entity from, Entity to, in TransformComponent t, in MachineComponent m)
    {
        var (grab, held, heldHand) = (op.Grab, op.Held, op.HeldHand);
        op.Grab = Entity.Null;
        if (grab != Entity.Null) (op.Held, op.HeldHand) = (grab, from);
        if (held == Entity.Null) return;
        if (heldHand == to && held.IsAlive() && held.Has<MachineControlComponent>())
        {
            if (grab == Entity.Null) (op.Held, op.HeldHand) = (Entity.Null, Entity.Null);
            ref var c = ref held.Get<MachineControlComponent>();
            Attach(ref op, held, in c, c.Target, in t, in m);
        }
        else if (grab != Entity.Null) LetGo(held); // a third hand: only one is remembered
    }

    /// <summary>Twists a held 3-axis joystick around its vertical yaw axis by <paramref name="deltaDegrees"/>.</summary>
    public static void Twist(ref MachineControlComponent c, float deltaDegrees)
    {
        if (c.Kind != ControlKind.Joystick) return;
        c.TwistTarget = Math.Clamp(c.TwistTarget + deltaDegrees, c.TwistMin, c.TwistMax);
    }

    /// <summary>Updates the held control's target from where the cursor is now.</summary>
    public static void Drag(ref MachineOperatorComponent op, ref MachineControlComponent c, in TransformComponent t, in MachineComponent m)
    {
        if (c.Kind is ControlKind.Button or ControlKind.Switch) return;
        if (c.Kind == ControlKind.Joystick)
        {
            // True 3-axis stick: cursor Y pitches forward/back, cursor X rolls left/right (twist is driven via wheel/Q/E).
            const float StickSpan = 0.14f;
            Vector2 delta = op.Cursor - op.GrabCursor;
            float pitchSpan = MathF.Max(1f, (c.Max - c.Min) * 0.5f);
            float rollSpan = MathF.Max(1f, (c.RollMax - c.RollMin) * 0.5f);
            c.Target = MachineJoint.Clamp(in c, op.GrabValue - (delta.Y / StickSpan) * pitchSpan);
            c.RollTarget = Math.Clamp((delta.X / StickSpan) * rollSpan, c.RollMin, c.RollMax);
            return;
        }
        var (_, normal, right, up, _) = MachineView.Panel(in t, in m);
        Vector3 axis = Vector3.Normalize(Vector3.Transform(c.Axis, t.Rotation));
        float facing = Vector3.Dot(axis, normal);

        // A knob facing the player turns with the cursor's angle about it.
        if (c.Kind == ControlKind.Rotary && MathF.Abs(facing) > 0.7f)
        {
            Vector2 pivot = PanelPoint(in t, in m, c.Pivot);
            if (Vector2.Distance(op.Cursor, pivot) < KnobDeadZone) return;
            float now = Angle(op.Cursor, pivot);
            float step = now - op.GrabAngle;
            step -= 360f * MathF.Round(step / 360f);
            op.GrabAngle = now;
            op.GrabTurn += step * MathF.Sign(facing);
            c.Target = MachineJoint.Clamp(in c, op.GrabValue + op.GrabTurn);
            // At a stop the turn does not wind up past it.
            op.GrabTurn = c.Target - op.GrabValue;
            return;
        }

        // Everything else follows the cursor along the way its grip travels across the panel.
        float probe = MachineControlGeometry.Turns(c.Kind) ? 1f : 0.01f;
        var from = MachineControlGeometry.ToWorld(in t, MachineControlGeometry.LocalHandle(in c, op.GrabValue));
        var to = MachineControlGeometry.ToWorld(in t, MachineControlGeometry.LocalHandle(in c, op.GrabValue + probe));
        Vector3 travel = (to - from).ToFloat() / probe;
        var across = new Vector2(Vector3.Dot(travel, right), Vector3.Dot(travel, up));
        float lengthSquared = across.LengthSquared();
        if (lengthSquared < 1e-10f) return;
        c.Target = MachineJoint.Clamp(in c, op.GrabValue + Vector2.Dot(op.Cursor - op.GrabCursor, across) / lengthSquared);
    }

    /// <summary>The active hand lets go.</summary>
    public static void Release(ref MachineOperatorComponent op)
    {
        LetGo(op.Grab);
        op.Grab = Entity.Null;
    }

    /// <summary>The hand that was left holding something lets go.</summary>
    public static void ReleaseHeld(ref MachineOperatorComponent op)
    {
        LetGo(op.Held);
        (op.Held, op.HeldHand) = (Entity.Null, Entity.Null);
    }

    private static void LetGo(Entity control)
    {
        if (control != Entity.Null && control.IsAlive() && control.Has<MachineControlComponent>())
            control.Get<MachineControlComponent>().Grabbed = false;
    }

    /// <summary>A machine-space point in cursor coordinates.</summary>
    public static Vector2 PanelPoint(in TransformComponent t, in MachineComponent m, Vector3 local)
    {
        var (anchor, _, right, up, _) = MachineView.Panel(in t, in m);
        Vector3 d = (MachineControlGeometry.ToWorld(in t, local) - anchor).ToFloat();
        return new Vector2(Vector3.Dot(d, right), Vector3.Dot(d, up));
    }

    private static float Angle(Vector2 at, Vector2 about) => MathF.Atan2(at.Y - about.Y, at.X - about.X) * 180f / MathF.PI;
}
