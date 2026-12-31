using System.Numerics;
using Asswipe.Shared.Prototypes.Cars;

namespace Asswipe.Shared.Data.Cars;

/// <summary>An engine and its gearbox, from one moment to the next.</summary>
/// <param name="Revs">Turns a minute.</param>
/// <param name="Started">Seconds the ignition has been on without it running yet.</param>
/// <param name="Shifting">Seconds until the next gear is in.</param>
public readonly record struct CarEngine(bool Running = false, float Revs = 0f, int Gear = 0, float Started = 0f, float Shifting = 0f)
{
    private const float ToWatts = MathF.Tau / 60f;
    /// <summary>Slower than this (turns a minute) it stands.</summary>
    private const float Stands = 20f;

    /// <param name="wheelRevs">How fast the driven wheels turn, in turns a minute, along the way the gear pushes.</param>
    /// <param name="coupled">Wheels on the ground hang on it.</param>
    /// <param name="torque">Nm on all driven wheels together, forwards.</param>
    /// <param name="burnt">Litres it used.</param>
    public CarEngine Step(CarRulesPrototype rules, in CarInput input, bool fuel, float wheelRevs, bool coupled, float dt, out float torque, out float burnt)
    {
        (torque, burnt) = (0f, 0f);
        if (!input.Start || !fuel || !Running)
        {
            float started = input.Start ? Started + dt : 0f;
            bool runs = fuel && started >= rules.StartTime;
            // It turns over slowly while it starts, and in vain without fuel.
            float turning = started > 0f && started < rules.CrankTime ? rules.IdleRevs * 0.35f : 0f, turns = Follow(Revs, turning, rules.RevsFollow, dt);
            return new CarEngine(runs, runs ? rules.IdleRevs : turning == 0f && turns < Stands ? 0f : turns, 0, runs ? 0f : started);
        }

        float gas = Math.Clamp(input.Gas, 0f, 1f);
        int gear = input.Reverse ? 0 : Math.Clamp(Gear, 0, rules.Gears.Count - 1);
        float ratio = input.Reverse ? rules.Backwards : rules.Gears[gear];
        float turned = MathF.Max(0f, input.Reverse ? -wheelRevs : wheelRevs) * ratio;
        // Below that the clutch slips.
        float revs = !coupled ? Follow(Revs, rules.IdleRevs + gas * (rules.MostRevs - rules.IdleRevs), rules.RevsFollow, dt)
            : Follow(Revs, MathF.Max(turned, rules.IdleRevs + gas * (rules.LaunchRevs - rules.IdleRevs)), rules.RevsFollow * 3f, dt);
        float shifting = MathF.Max(0f, Shifting - dt);

        float gives = revs >= rules.MostRevs ? 0f : At(rules.Torque, revs) * gas;
        burnt = (rules.IdleBurn + gives * revs * ToWatts / 1000f * rules.WorkBurn) * dt / 3600f;
        float holds = rules.Holds * (1f - gas) * Math.Clamp((turned - rules.IdleRevs) / (rules.MostRevs - rules.IdleRevs), 0f, 1.5f);
        if (coupled && shifting <= 0f) torque = (gives - holds) * ratio * (input.Reverse ? -1f : 1f);

        if (shifting <= 0f && !input.Reverse && coupled)
        {
            if (turned > rules.UpRevs && gear < rules.Gears.Count - 1) (gear, shifting) = (gear + 1, rules.ShiftTime);
            else if (turned < rules.DownRevs && gear > 0) (gear, shifting) = (gear - 1, rules.ShiftTime);
        }
        return new CarEngine(true, revs, gear, 0f, shifting);
    }

    private static float Follow(float from, float to, float rate, float dt) => to + (from - to) * MathF.Exp(-rate * dt);

    private static float At(List<Vector2> curve, float x)
    {
        for (int i = 1; i < curve.Count; i++)
            if (x <= curve[i].X) return curve[i - 1].Y + (curve[i].Y - curve[i - 1].Y) * Math.Clamp((x - curve[i - 1].X) / MathF.Max(curve[i].X - curve[i - 1].X, 1e-3f), 0f, 1f);
        return curve.Count > 0 ? curve[^1].Y : 0f;
    }
}
