using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Player;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;

namespace Asswipe.Client.Systems.Animation;

/// <summary>Uses the rig's baked firearm pose, including the hips and both foot effectors.
/// Guard transitions supply the weight. Locomotion adds the shuffle stride to that stance.</summary>
public sealed class FirearmStanceSystem : EntitySystem
{
    public const string Pose = "Firearm_Stance";

    public const string Ready = "Firearm_Ready", Run = "Firearm_Run";

    public static bool Owns(string? pose) => pose is Pose or Ready or Run;

    public static string Select(Entity rig, in CombatMovementComponent movement)
    {
        if (rig.Has<AimComponent>() && rig.Get<AimComponent>().Aiming) return Pose;
        var up = Vector3.Transform(Vector3.UnitY, rig.Get<TransformComponent>().Rotation);
        var horizontal = movement.Velocity - Vector3.Dot(movement.Velocity, up) * up;
        bool running = rig.Get<GuardPoseStateComponent>().Current.Pose == Run;
        // Leave a little space between entering and leaving the run as speed settles.
        return horizontal.Length() > movement.WalkSpeed * (running ? 1.02f : 1.12f) ? Run : Ready;
    }

    public bool Blend(in PoseEvaluationEvent frame, string pose, float weight) =>
        frame.Blend(pose, weight, RigPoseMath.IsFullBody);

    public static bool Shuffle(Entity rig)
    {
        if (!rig.Has<CombatMovementComponent>()) return false;
        if (rig.Has<GuardPoseStateComponent>())
        {
            ref readonly var stance = ref rig.Get<GuardPoseStateComponent>();
            if (stance.Active && Owns(stance.Current.Pose)) return stance.Current.Pose != Run;
        }
        return rig.Get<CombatMovementComponent>().SquaredUp;
    }
}
