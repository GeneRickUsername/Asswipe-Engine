using System.Numerics;
using Asswipe.Shared.Extensions;
using Asswipe.Shared.Prototypes.Cars;

namespace Asswipe.Shared.Data.Cars;

/// <summary>When and where the feet of a walking car step, and how a leg bends to its foot. Only for how it looks: CarGear holds it up.</summary>
public static class LegStep
{
    /// <summary>Slower than this (m/s) feet go back to where they stand best, once they are this far (m) from there.</summary>
    private const float Slow = 0.3f, Neat = 0.12f;
    /// <summary>A foot comes down this share of a step ahead of where it stands best.</summary>
    private const float Leads = 0.6f;

    /// <summary>Whether a foot has to step.</summary>
    /// <param name="off">Where it stands, from where it stands best (m).</param>
    /// <param name="moves">How fast the car goes over the ground there (m/s).</param>
    public static bool Due(CarRulesPrototype rules, Vector3 off, Vector3 moves)
    {
        float fast = moves.Length();
        if (fast < Slow) return off.Length() > Neat;
        return Vector3.Dot(off, moves) < -rules.Stride * fast || off.Length() > rules.Stride + Lead(rules, moves).Length();
    }

    /// <summary>A foot is so far off that it can't wait for the others.</summary>
    public static bool Overdue(CarRulesPrototype rules, Vector3 off) => off.Length() > (rules.Thigh + rules.Shin) * 0.6f;

    /// <summary>How far ahead of where it stands best a foot comes down.</summary>
    public static Vector3 Lead(CarRulesPrototype rules, Vector3 moves) => moves * (rules.StepTime * Leads);

    /// <summary>How high a foot is lifted when so much (0..1) of its step is done.</summary>
    public static float Height(CarRulesPrototype rules, float done) => rules.StepHeight * MathF.Sin(MathF.PI * Math.Clamp(done, 0f, 1f));

    /// <summary>Where the knee is, bent forward, and where the ankle gets to.</summary>
    public static (Vector3 Knee, Vector3 Ankle) Bend(CarRulesPrototype rules, Vector3 hip, Vector3 ankle, Vector3 ahead)
    {
        // It starts out bent the right way, with both bones as long as they are: the solver only looks at the ankle to see if it is done.
        Vector3 to = ankle - hip, knee = Vector3.Normalize(to * 0.5f + ahead * rules.Thigh) * rules.Thigh;
        Span<Vector3> joints = [Vector3.Zero, knee, knee + Vector3.Normalize(to - knee) * rules.Shin];
        FabrikSolver.Solve(joints, [rules.Thigh, rules.Shin], to, 24, 1e-3f);
        return (hip + joints[1], hip + joints[2]);
    }
}
