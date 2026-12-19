using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Animation;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// A jump leans the body forward into the direction of travel while it rises and back while it comes down, by the
/// vertical speed (full at take-off speed), sprung, and weighted by the jump layer so it eases in and out with it.
/// A standing jump leans a little over its facing.
///
/// <para>Split out of ManeuverAnimationSystem, which still calls <see cref="LeanIntoJump"/> at the same point. The tuning is
/// the rig's <see cref="JumpLeanConfigComponent"/>; the spring is its <see cref="JumpLeanStateComponent"/>.</para>
/// </summary>
public sealed class JumpLeanAnimationSystem : EntitySystem
{
    [Dependency] private RigGroundingSystem _grounding = default!;

    /// <summary>Last frame's jump lean (degrees, + = forward into the travel) (tests, debug).</summary>
    public float LastJumpLean { get; private set; }

    /// <summary>True while the rig holds a jump lean (in the air, or until the spring settles).</summary>
    public bool IsActive(Entity rig) => rig.Has<JumpLeanStateComponent>() && rig.Get<JumpLeanStateComponent>().Active;

    public void LeanIntoJump(Entity rig, Entity rootBone, in CombatMovementComponent move, in PoseEvaluationEvent ev, float air, bool record)
    {
        const float deg = MathF.PI / 180f;
        if (!rig.Has<JumpLeanConfigComponent>() || !rig.Has<JumpLeanStateComponent>() || !rig.Has<TransformComponent>()) return;
        ref readonly var cfg = ref rig.Get<JumpLeanConfigComponent>();
        ref var st = ref rig.Get<JumpLeanStateComponent>();
        Quaternion rigRot = rig.Get<TransformComponent>().Rotation;
        Vector3 up = Vector3.Transform(Vector3.UnitY, rigRot);
        float vUp = Vector3.Dot(move.Velocity, up);
        Vector3 h = move.Velocity - up * vUp;
        Vector3 hBody = Vector3.Transform(h, Quaternion.Inverse(rigRot));
        hBody.Y = 0f;
        float speed = hBody.Length();
        Vector3 dir = speed > cfg.MinTravelSpeed ? hBody / speed : Vector3.UnitZ;
        float travel = Math.Clamp(cfg.MinTravelShare + speed * cfg.TravelShareSlope, cfg.MinTravelShare, cfg.MaxTravelShare);
        bool inAir = move.Mode == MovementMode.Airborne && !move.Grounded;
        float want = inAir ? Math.Clamp(vUp / MathF.Max(cfg.MinJumpSpeed, move.JumpSpeed), -1f, 1f) * cfg.MaxLean * travel : 0f;
        float a = st.Active ? st.Angle : 0f, v = st.Active ? st.Velocity : 0f;
        SpringDamper.Step(ref a, ref v, want, cfg.Frequency, cfg.Damping, MathF.Max(0f, ev.DeltaTime));
        if (!inAir && MathF.Abs(a) < cfg.SettleAngle && MathF.Abs(v) < cfg.SettleVelocity)
        {
            st = new JumpLeanStateComponent();
            if (record) LastJumpLean = 0f;
            return;
        }
        st.Active = true; st.Angle = a; st.Velocity = v;
        float angle = a * Math.Clamp(air, 0f, 1f);
        if (record) LastJumpLean = angle;
        if (MathF.Abs(angle) < cfg.MinApplied) return;
        // About up x dir by +a the top turns toward dir (forward into the travel).
        Vector3 axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, dir));
        float hip = _grounding.HipHeight(rig, ev.WorkingBones);
        RigPoseMath.TransformRoot(rig, rootBone, ev.WorkingBones, Quaternion.CreateFromAxisAngle(axis, angle * deg), new Vector3(0f, hip, 0f), Vector3.Zero);
    }
}
