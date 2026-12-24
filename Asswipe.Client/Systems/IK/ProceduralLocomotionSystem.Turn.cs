using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Extensions;

namespace Asswipe.Client.Systems.IK;

/// <summary>
/// Steps while a creature with legs along a body turns (<see cref="CreatureRigComponent"/>): each foot goes the way the ground
/// goes by under it, which is another way in front than at the back. A person turns on the spot and needs none of this.
/// </summary>
public sealed partial class ProceduralLocomotionSystem
{
    /// <summary>The most a turn adds to a step, as a share of the step.</summary>
    private const float MostTurnStep = 1f;

    private readonly RigMap<(Quaternion Was, Vector3 Rate)> _turning = new();

    /// <summary>How fast a creature turns (rad/s, about the axis it points along). Zero for people.</summary>
    private Vector3 TurnRate(Entity rig, Quaternion now, float dt)
    {
        if (!rig.Has<CreatureRigComponent>() || dt <= 0f) return Vector3.Zero;
        var (was, rate) = _turning.TryGetValue(rig, out var known) ? known : (now, Vector3.Zero);
        var by = Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Inverse(was), now));
        if (by.W < 0f) by = -by;
        var fresh = new Vector3(by.X, by.Y, by.Z) * (2f / dt);
        rate = FabrikSolver.IsFinite(fresh) ? Vector3.Lerp(rate, fresh, 1f - MathF.Exp(-15f * dt)) : Vector3.Zero;
        _turning[rig] = (now, rate);
        return rate;
    }

    /// <summary>What a turn adds to where a foot is in its step.</summary>
    /// <param name="along">Where the step alone has it, along the way the body goes.</param>
    /// <param name="fromMiddle">Where the foot rests, from the middle of the body.</param>
    public static Vector3 TurnStep(Vector3 rate, Vector3 fromMiddle, float along, float speed, float stride)
    {
        // Slower than this it stands, and its steps take no time from the way it goes.
        const float slowest = 0.1f;
        var add = Vector3.Cross(rate, fromMiddle) * (along / MathF.Max(speed, slowest));
        float most = stride * 0.5f * MostTurnStep;
        return add.LengthSquared() > most * most ? Vector3.Normalize(add) * most : add;
    }
}
