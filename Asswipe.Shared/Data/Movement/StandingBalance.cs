using System.Numerics;

namespace Asswipe.Shared.Data.Movement;

/// <summary>What a standing body did about its balance this step.</summary>
public enum BalanceOutcome : byte { Holds, Steps, Falls }

/// <summary>How a body balances. Lengths in metres, times in seconds.</summary>
public record struct BalanceTuning
{
    public BalanceTuning() { }

    /// <summary>Muscle stiffness pulling the centre of mass back over the feet (1/s^2, at full legs and gain), and its damping (1/s).</summary>
    public float Stiffness = 40f, Damping = 9f;
    /// <summary>About half a foot's length.</summary>
    public float FootRadius = 0.12f;
    /// <summary>Longest recovery step, at full legs.</summary>
    public float MaxStep = 0.6f;
    public float StepTime = 0.24f;
    /// <summary>The most steps in a row before it gives up and falls.</summary>
    public int MaxSteps = 3;
    /// <summary>Most the centre of mass can be off before the body has gone past saving.</summary>
    public float MaxOffset = 0.45f;
}

/// <summary>What there is to balance with now.</summary>
/// <param name="Center">Where the centre of mass is over the ground, as the pose has it.</param>
/// <param name="Height">How high (m) it is over the feet.</param>
/// <param name="Legs">What the legs together can do (0..1).</param>
/// <param name="Gain">What pain leaves of the muscles (0..1).</param>
/// <param name="Buckle">How far a knee has given way (0..1).</param>
public readonly record struct Stance(Vector3 Center, float Height, float Legs, float Gain, float Buckle);

/// <summary>
/// A standing body as an inverted pendulum over its feet. Where it has to step to stop falling comes from its weight and
/// speed, not from how many legs it has: the feet only say how much ground there is to stand on.
/// </summary>
public class StandingBalance
{
    private const float DefaultGravity = 9.81f;

    /// <summary>Centre of mass offset from where the pose has it (m, across the ground), and its velocity.</summary>
    public Vector3 Offset, Velocity;
    public float StepLeft;
    public int Steps;
    public float CalmTime;
    /// <summary>Last measures: where it would have to step to stop, how far outside the feet that is, and how far it can step (m).</summary>
    public Vector3 Capture;
    public float Outside, Reach;
    /// <summary>How fast (1/s) the body tips.</summary>
    public float Tips;
    /// <summary>Seconds the feet cannot step (a sweep).</summary>
    public float Hobbled;
    /// <summary>Seconds of grace after getting up (it steps, but doesn't fall straight back down).</summary>
    public float Grace;
    /// <summary>The way (and how fast, m/s) the feet go in a recovery step.</summary>
    public Vector3 StepVelocity;

    /// <summary>One step of time. After <see cref="BalanceOutcome.Falls"/> the caller lets it fall.</summary>
    /// <param name="feet">Where the feet stand.</param>
    /// <param name="gravity">Live local gravity magnitude (m/s²), scaling pendulum tip speed on low-G/high-G worlds.</param>
    public BalanceOutcome Step(in BalanceTuning tuning, in Stance stance, IReadOnlyList<Vector3> feet, Vector3 up, float dt, float gravity = DefaultGravity)
    {
        if (feet.Count == 0) return BalanceOutcome.Falls;
        Hobbled = MathF.Max(0f, Hobbled - dt);
        float height = MathF.Max(0.4f, stance.Height);
        float g = Math.Clamp(gravity, 0.25f, 40f);
        float stiffness = tuning.Stiffness * (0.25f + 0.75f * stance.Legs) * (0.3f + 0.7f * stance.Gain) * (1f - 0.6f * stance.Buckle);
        Velocity += (Offset * (g / height - stiffness) - Velocity * tuning.Damping) * dt;
        Velocity -= up * Vector3.Dot(Velocity, up);
        Offset += Velocity * dt;
        Offset -= up * Vector3.Dot(Offset, up);

        // Across the ground, in two axes of it.
        Vector3 one = Vector3.Normalize(Vector3.Cross(MathF.Abs(up.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY, up)), other = Vector3.Cross(up, one);
        Vector2 Ground(Vector3 p) => new(Vector3.Dot(p, one), Vector3.Dot(p, other));
        var standing = feet.Select(Ground).ToList();
        Tips = MathF.Sqrt(g / height);
        Vector3 toCapture = Offset + Velocity / Tips;
        Capture = stance.Center + toCapture;
        // A pose may hold the body beside its feet. That much is no reason to step.
        float posed = MathF.Max(0f, FootSupport.Outside(Ground(stance.Center), standing) - tuning.FootRadius);
        Outside = MathF.Max(0f, FootSupport.Outside(Ground(Capture), standing) - tuning.FootRadius - posed);
        Reach = tuning.MaxStep * (0.35f + 0.65f * stance.Legs) * (0.5f + 0.5f * stance.Gain);

        var outcome = BalanceOutcome.Holds;
        if (StepLeft > 0f)
        {
            // The feet are going under the body, which takes the offset and the momentum out with it.
            StepLeft -= dt;
            float absorb = MathF.Min(1f, dt / MathF.Max(0.05f, tuning.StepTime) * 1.6f);
            Offset *= 1f - absorb;
            Velocity *= 1f - absorb * 0.85f;
            if (StepLeft > 0f) outcome = BalanceOutcome.Steps;
        }
        else if (Outside > 0.02f)
        {
            float distance = toCapture.Length();
            bool lost = distance > Reach * 1.6f || Steps >= tuning.MaxSteps || Offset.Length() > tuning.MaxOffset || Hobbled > 0f;
            // Just up off the floor: it steps instead of falling straight back down.
            if (lost && Grace > 0f && Hobbled <= 0f) { lost = false; Steps = Math.Min(Steps, tuning.MaxSteps - 1); }
            if (lost) { Steps = 0; return BalanceOutcome.Falls; }
            // The feet go under the capture point, a little past it.
            Vector3 way = distance > 1e-4f ? toCapture / distance : Vector3.Zero;
            StepVelocity = way * (MathF.Min(Reach, distance + 0.05f) / MathF.Max(0.08f, tuning.StepTime));
            StepLeft = tuning.StepTime;
            Steps++;
            outcome = BalanceOutcome.Steps;
        }

        CalmTime = Offset.LengthSquared() < 1e-4f && Velocity.LengthSquared() < 0.01f ? CalmTime + dt : 0f;
        if (CalmTime > 0.4f) Steps = 0;
        return outcome;
    }

    /// <summary>What legs together can stand on: mostly the best one (a body stands, hops and limps on one good leg), some of the others.</summary>
    /// <param name="legs">What each leg can do (0..1), 0 for one that is gone.</param>
    public static float Strength(IReadOnlyList<float> legs)
    {
        if (legs.Count == 0) return 0f;
        float best = legs.Max();
        return legs.Count == 1 ? best : 0.65f * best + 0.35f * (legs.Sum() - best) / (legs.Count - 1);
    }
}
