using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Step 4 of the active-ragdoll balance (Physics / -13): whether recovery is still possible, and getting back up.
/// <list type="bullet">
/// <item>The balance gives up (<see cref="BalanceMetricsComponent.IsRecoverable"/> false) only when <b>both</b> the pelvis has
/// sunk below <see cref="CollapseHeight"/> of its standing height <b>and</b> the Capture Point is beyond what the legs (and
/// an arm holding or bracing) can reach while the trunk leans past <see cref="CollapseTilt"/>. Then it collapses: every
/// servo's <c>MaximumForce</c> drops near zero (<see cref="CollapseForce"/>), the IK and pose tracking stop (the balance
/// lets go of the chains) and HitReactionSystem takes it down.</item>
/// <item>On the ground, once the centre of mass is still and the pain low, the servos' force and frequency ramp back up
/// over <see cref="RampSeconds"/> while the get-up pose blends in (HitReactionSystem's righting and get-up), so it stands
/// back up instead of snapping.</item>
/// </list>
/// </summary>
public sealed class FallAndRecoveryStateSystem : EntitySystem
{
    [Dependency] private RagdollSystem _ragdolls = default!;
    [Dependency] private BepuPhysicsSystem _bepu = default!;

    public override ExecutionPhase Phase => ExecutionPhase.Physics;
    public override int Order => -13;

    /// <summary>Pelvis height (share of standing) and trunk lean (degrees) past which, with the Capture Point out of reach, it
    /// can't recover.</summary>
    public float CollapseHeight { get; set; } = 0.55f;
    public float CollapseTilt { get; set; } = 50f;
    /// <summary>Servo force scale once collapsed (near zero: a body, not a puppet).</summary>
    public float CollapseForce { get; set; } = 0.04f;
    /// <summary>Servo spring frequency (Hz) once collapsed; it climbs back up with the force.</summary>
    public float CollapseFrequency { get; set; } = 3f;
    /// <summary>Still on the ground: the centre of mass slower than this (m/s), the pain under <see cref="GetUpPain"/>.</summary>
    public float StillSpeed { get; set; } = 0.15f;
    public float GetUpPain { get; set; } = 0.3f;
    /// <summary>Seconds for the servos to ramp from collapsed back to full.</summary>
    public float RampSeconds { get; set; } = 1.2f;

    /// <summary>Collapses so far (tests, debug).</summary>
    public int Collapses { get; private set; }

    private readonly QueryDescription _query = new QueryDescription().WithAll<ActiveRagdollRigComponent, BalanceMetricsComponent, RagdollComponent>();

    public override void Update(float deltaTime)
    {
        float dt = _bepu.PeekStepTime(deltaTime);
        Core.World.Query(in _query, (Entity e, ref ActiveRagdollRigComponent rig, ref BalanceMetricsComponent m, ref RagdollComponent ragdoll) =>
        {
            if (ragdoll.Mode == RagdollMode.Animated || !rig.Bound)
            {
                // Back on animation (or never built): nothing is collapsed.
                rig.ForceScale = 1f;
                return;
            }

            if (rig.Balancing)
            {
                float reach = m.StepReach;
                if (e.Has<ArmGrabStateComponent>())
                {
                    var arms = e.Get<ArmGrabStateComponent>();
                    if (arms.Left.IsGrabbing || arms.Right.IsGrabbing || arms.Left.Task == ArmTask.Brace || arms.Right.Task == ArmTask.Brace)
                        reach += rig.ArmLength;
                }
                bool sunk = m.PelvisHeightRatio < CollapseHeight;
                bool outOfReach = m.CaptureDistance > reach && m.PelvisTiltAngle > CollapseTilt;
                m.IsRecoverable = !(sunk && outOfReach);
                if (!m.IsRecoverable)
                {
                    Collapse(ref rig, ref m);
                    return;
                }
                rig.ForceScale = MathF.Min(1f, rig.ForceScale + dt / MathF.Max(0.05f, RampSeconds));
                return;
            }

            // Down (collapsed, or knocked down by something else): ramp the servos back up once it lies still and the pain
            // has eased, while the get-up pose blends in.
            if (rig.ForceScale < 1f)
            {
                float pain = e.Has<PainStateComponent>() ? e.Get<PainStateComponent>().PainIntensity : 0f;
                bool still = m.CoMVelocity.Length() < StillSpeed;
                if (_ragdolls.TryGetCenterOfMass(e, out _, out var vel, out _)) { m.CoMVelocity = vel; still = vel.Length() < StillSpeed; }
                bool gettingUp = e.Has<HitReactionComponent>() && e.Get<HitReactionComponent>().Righting > 0f;
                if ((still && pain < GetUpPain) || gettingUp)
                {
                    rig.ForceScale = MathF.Min(1f, rig.ForceScale + dt / MathF.Max(0.05f, RampSeconds));
                }
                else
                {
                    // Still falling or writhing: the frequencies stay low.
                    for (int j = 0; j < rig.Frequency.Length; j++) rig.Frequency[j] = MathF.Min(rig.Frequency[j], CollapseFrequency);
                }
            }
        });
    }

    private void Collapse(ref ActiveRagdollRigComponent rig, ref BalanceMetricsComponent m)
    {
        rig.Balancing = false;
        rig.ForceScale = CollapseForce;
        if (rig.Frequency != null)
            for (int j = 0; j < rig.Frequency.Length; j++) rig.Frequency[j] = MathF.Min(rig.Frequency[j], CollapseFrequency);
        m.Strategy = BalanceStrategy.Collapsed;
        m.ActiveSwingFoot = SwingFoot.None;
        m.LegWeight = 0f;
        Collapses++;
    }
}
