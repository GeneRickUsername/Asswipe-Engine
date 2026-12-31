using Asswipe.Shared.Components.Machines;

namespace Asswipe.Shared.Machines;

/// <summary>
/// The 1-DOF joint of a machine control: a damped spring with limits, detents, inertia and a grabbing hand, integrated
/// semi-implicitly in small substeps so stiff springs (button caps) stay stable. Pure and deterministic: it touches only
/// the component, so the server and the client agree and it can be tested without a world.
/// </summary>
public static class MachineJoint
{
    /// <summary>Longest substep (s). A stiff spring needs about this to stay stable at a 60 Hz frame.</summary>
    public const float MaxSubstep = 1f / 240f;
    public const int MaxSubsteps = 16;

    /// <summary>Button or switch counts as pressed past this fraction of its travel, and released again below the other.</summary>
    public const float PressFraction = 0.8f, ReleaseFraction = 0.5f;

    public static void Initialize(ref MachineControlComponent c)
    {
        if (c.Initialized) return;
        c.Initialized = true;
        if (c.Max < c.Min) (c.Min, c.Max) = (c.Max, c.Min);
        c.Value = Clamp(in c, c.Rest);
        c.Velocity = 0f;
        c.Target = c.Value;
        c.StepIndex = StepOf(in c, c.Value);
    }

    /// <summary>Advances the control by <paramref name="dt"/> seconds.</summary>
    public static void Step(ref MachineControlComponent c, float dt)
    {
        Initialize(ref c);
        if (!(dt > 0f) || !float.IsFinite(dt)) return;

        int n = Math.Clamp((int)MathF.Ceiling(dt / MaxSubstep), 1, MaxSubsteps);
        float h = dt / n;
        float inertia = c.Inertia > 1e-4f ? c.Inertia : 1e-4f;
        for (int i = 0; i < n; i++)
        {
            float a = -c.Spring * (c.Value - c.Rest) - c.Damping * c.Velocity + DetentForce(in c, c.Value);
            if (c.Grabbed) a += c.GrabStiffness * (c.Target - c.Value);
            c.Velocity += a / inertia * h;
            c.Value += c.Velocity * h;

            if (!c.Multiturn)
            {
                if (c.Value < c.Min) { c.Value = c.Min; if (c.Velocity < 0f) c.Velocity = 0f; }
                else if (c.Value > c.Max) { c.Value = c.Max; if (c.Velocity > 0f) c.Velocity = 0f; }
            }

            if (c.Kind == ControlKind.Joystick)
            {
                float ar = -c.Spring * c.RollValue - c.Damping * c.RollVelocity + (c.Grabbed ? c.GrabStiffness * (c.RollTarget - c.RollValue) : 0f);
                c.RollVelocity += ar / inertia * h;
                c.RollValue += c.RollVelocity * h;
                if (c.RollValue < c.RollMin) { c.RollValue = c.RollMin; if (c.RollVelocity < 0f) c.RollVelocity = 0f; }
                else if (c.RollValue > c.RollMax) { c.RollValue = c.RollMax; if (c.RollVelocity > 0f) c.RollVelocity = 0f; }

                float at = -c.Spring * c.TwistValue - c.Damping * c.TwistVelocity + (c.Grabbed ? c.GrabStiffness * (c.TwistTarget - c.TwistValue) : 0f);
                c.TwistVelocity += at / inertia * h;
                c.TwistValue += c.TwistVelocity * h;
                if (c.TwistValue < c.TwistMin) { c.TwistValue = c.TwistMin; if (c.TwistVelocity < 0f) c.TwistVelocity = 0f; }
                else if (c.TwistValue > c.TwistMax) { c.TwistValue = c.TwistMax; if (c.TwistVelocity > 0f) c.TwistVelocity = 0f; }
            }
        }
    }

    /// <summary>Button and switch hysteresis. Returns the edge this step: +1 pressed, -1 released, 0 none (latching toggles on +1 and never reports -1).</summary>
    public static int UpdatePressed(ref MachineControlComponent c)
    {
        if (c.Kind is not (ControlKind.Button or ControlKind.Switch)) return 0;
        float travel = c.Max - c.Min;
        if (travel <= 0f) return 0;
        float f = (c.Value - c.Min) / travel;
        if (c.Latching)
        {
            // Toggles once per push: on the cap going down, re-armed when it comes back up.
            if (!c.CapDown && f >= PressFraction) { c.CapDown = true; c.Pressed = !c.Pressed; return 1; }
            if (c.CapDown && f <= ReleaseFraction) c.CapDown = false;
            return 0;
        }
        if (!c.Pressed && f >= PressFraction) { c.Pressed = true; return 1; }
        if (c.Pressed && f <= ReleaseFraction) { c.Pressed = false; return -1; }
        return 0;
    }

    /// <summary>Quantised step of a value: the step number for a stepped control, the nearest detent for a selector, else 0.</summary>
    public static int StepOf(in MachineControlComponent c, float value)
    {
        if (c.Steps > 1)
        {
            float span = c.Max - c.Min;
            if (span <= 0f) return 0;
            float f = Math.Clamp((value - c.Min) / span, 0f, 1f);
            return (int)MathF.Round(f * (c.Steps - 1));
        }
        if (c.Detents is { Length: > 0 })
        {
            int best = 0; float bestD = float.MaxValue;
            for (int i = 0; i < c.Detents.Length; i++)
            {
                float d = MathF.Abs(value - c.Detents[i]);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }
        return 0;
    }

    /// <summary>Value at a step of a stepped control (the inverse of <see cref="StepOf"/>).</summary>
    public static float ValueOfStep(in MachineControlComponent c, int step) =>
        c.Steps > 1 ? c.Min + (c.Max - c.Min) * Math.Clamp(step, 0, c.Steps - 1) / (c.Steps - 1) : c.Value;

    public static float Clamp(in MachineControlComponent c, float v) => c.Multiturn ? v : Math.Clamp(v, c.Min, c.Max);

    /// <summary>Pull toward the nearest detent while within its band (a click-stop), zero outside.</summary>
    private static float DetentForce(in MachineControlComponent c, float x)
    {
        if (c.Detents is not { Length: > 0 } || c.DetentStrength <= 0f) return 0f;
        float band = c.DetentBand > 0f ? c.DetentBand : MathF.Max(1e-4f, (c.Max - c.Min) * 0.05f);
        float nearest = c.Detents[0]; float bestD = MathF.Abs(x - nearest);
        for (int i = 1; i < c.Detents.Length; i++)
        {
            float d = MathF.Abs(x - c.Detents[i]);
            if (d < bestD) { bestD = d; nearest = c.Detents[i]; }
        }
        return bestD <= band ? c.DetentStrength * (nearest - x) : 0f;
    }
}
