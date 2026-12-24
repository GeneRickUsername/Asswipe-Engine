using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;

namespace Asswipe.Client.Systems.Animation;

/// <summary>Creatures that are made of parts breathe, shift their weight and look around (<see cref="CreatureRigComponent"/>).</summary>
public sealed class CreatureIdleSystem : EntitySystem
{
    private const float ToRadians = MathF.PI / 180f, EasePerSecond = 3f;

    public override void Update(float deltaTime) { }

    [Event]
    public void OnPose(ref PoseEvaluationEvent ev)
    {
        if (ev.Stage != PoseEvaluationStage.Locomotion || !ev.RootEntity.Has<CreatureRigComponent>()) return;
        ref var rig = ref ev.RootEntity.Get<CreatureRigComponent>();
        rig.Weight = Math.Clamp(rig.Weight + (rig.Still || ev.RootEntity.Has<DeadComponent>() ? -1f : 1f) * EasePerSecond * ev.DeltaTime, 0f, 1f);
        rig.Time += ev.DeltaTime;
        if (rig.Weight <= 0f || rig.Spine is not { Length: > 1 } spine) return;

        var (breath, sway, look) = AnglesAt(rig, rig.Time);
        Turn(ev, spine[0], Quaternion.CreateFromAxisAngle(Vector3.UnitZ, sway * rig.Weight));
        // The back bends with a breath, and what is after it stays level.
        if (spine.Length > 2)
        {
            Turn(ev, spine[spine.Length / 2 - 1], Quaternion.CreateFromAxisAngle(Vector3.UnitX, -breath * rig.Weight));
            Turn(ev, spine[spine.Length / 2], Quaternion.CreateFromAxisAngle(Vector3.UnitX, breath * rig.Weight));
        }
        Turn(ev, spine[^1], Quaternion.CreateFromAxisAngle(Vector3.UnitY, look * rig.Weight));
    }

    private static void Turn(in PoseEvaluationEvent ev, string bone, Quaternion by)
    {
        if (ev.Bones.TryGetValue(bone, out var entity)) RigPoseMath.RotateBoneInCharSpace(ev.RootEntity, entity, ev.WorkingBones, by);
    }

    /// <summary>Radians. It looks to one side for a while, then to the other.</summary>
    public static (float Breath, float Sway, float Look) AnglesAt(in CreatureRigComponent rig, float time)
    {
        float Wave(float rate) => MathF.Sin(MathF.Tau * rate * time);
        return (Wave(rig.BreathRate) * rig.Breath * ToRadians, Wave(rig.SwayRate) * rig.Sway * ToRadians, MathF.Tanh(2.5f * Wave(rig.LookRate)) * rig.Look * ToRadians);
    }
}
