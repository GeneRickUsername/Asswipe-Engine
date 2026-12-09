using System;

namespace Asswipe.Shared.Movement;

/// <summary>
/// The wall-run gait, shared by the movement (which sets the run cycle's length, so the arm pump keeps the same cadence)
/// and the wall animation (which places the feet on the face). One cycle is two steps; a planted foot covers one step of
/// the body's travel. The step grows with speed up to what a leg can reach below the hips, so a fast run takes long
/// strides at a running cadence (about 5 steps a second at full speed, against about 18 before) instead of short quick ones.
/// </summary>
public static class WallGait
{
    /// <summary>Shortest and longest step on the wall (m).</summary>
    public const float MinStep = 0.45f, MaxStep = 1.35f;
    /// <summary>Step length (m) per (m/s) of speed in the wall plane, before the clamp.</summary>
    public const float StepPerSpeed = 0.2f;

    /// <summary>One step's length (m) at this speed in the wall plane.</summary>
    public static float Step(float speed, float maxStep = MaxStep) =>
        Math.Clamp(MinStep + MathF.Max(0f, speed - 1f) * StepPerSpeed, MinStep, MathF.Max(MinStep, maxStep));

    /// <summary>One cycle's length (m): two steps.</summary>
    public static float Cycle(float speed, float maxStep = MaxStep) => 2f * Step(speed, maxStep);
}
