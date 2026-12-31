using System.Numerics;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Arch.Core.Extensions;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Limp bodies that came to rest. Setting a joint wakes its bodies, so a body that lies still is left alone; physics then puts
/// it to sleep, and it costs nothing until something touches it, the floor goes, or gravity or the wind changes.
/// </summary>
public sealed partial class RagdollSystem
{
    /// <summary>Limp bodies may fall asleep.</summary>
    public bool Sleeping { get; set; } = true;

    /// <summary>How long (s) every part must be still before the body is left alone.</summary>
    public float StillSeconds { get; set; } = 0.5f;

    /// <summary>
    /// Speed (m/s) and spin (rad/s) under which a part counts as still. The spin is generous: the soft joint limits keep the head of a
    /// body at rest twitching, and that only stops once it is left alone. Physics waits for real stillness before it sleeps.
    /// </summary>
    public float StillSpeed { get; set; } = 0.2f;
    public float StillSpin { get; set; } = 2.5f;

    /// <summary>A body only rests where something at least this strong (m/s²) holds it down. Elsewhere it floats on.</summary>
    public float LeastRestingPull { get; set; } = 0.5f;

    /// <summary>A change in what pushes on a sleeping body (m/s²) that wakes it.</summary>
    public float WakingPush { get; set; } = 0.5f;

    /// <summary>The body sleeps and nothing changed: there is nothing to do for it this frame.</summary>
    private bool StaysAsleep(Entity rig, RagdollInstance instance, ref RagdollComponent ragdoll)
    {
        bool wasAsleep = ragdoll.Asleep;
        if (instance.Verlet is { } verlet)
        {
            bool canSleepMode = ragdoll.Mode == RagdollMode.Limp
                || (ragdoll.Mode == RagdollMode.Active && ragdoll.Balance <= 0.05f &&
                    (verlet.RootWorldPosition - Asswipe.Client.Context.RenderFrameContext.Eye).LengthSquared > 10.0 * 10.0);
            if (!Sleeping || ragdoll.HoldRoot || !canSleepMode || ragdoll.PhysicsWeight < 1f || !verlet.Asleep)
            {
                ragdoll.Asleep = false;
                instance.RestPushValid = false;
                return false;
            }
            // Check gravity/wind changes on a low staggered cadence so 300 sleeping Verlet ragdolls cost almost zero CPU.
            if (!instance.RestPushValid)
            {
                instance.RestPush = _bepu.PushAt(verlet.RootWorldPosition);
                instance.RestPushValid = true;
            }
            else if (((Timing.CurFrame + (uint)rig.Id) & 31u) == 0u)
            {
                var push = _bepu.PushAt(verlet.RootWorldPosition);
                if (Vector3.DistanceSquared(push, instance.RestPush) > WakingPush * WakingPush)
                {
                    verlet.Asleep = false;
                    verlet.StillTime = 0f;
                    instance.RestPushValid = false;
                    ragdoll.Asleep = false;
                    return false;
                }
            }
            if (rig.Has<DeadComponent>()) ragdoll.Consciousness = 0f;
            ragdoll.RootBodyPosition = verlet.RootWorldPosition;
            ragdoll.HasRootBody = true;
            ragdoll.Asleep = true;
            return true;
        }

        ragdoll.Asleep = false;
        if (!Sleeping || ragdoll.HoldRoot || ragdoll.Mode != RagdollMode.Limp || ragdoll.PhysicsWeight < 1f || instance.RootSlot < 0) return false;
        var root = instance.Slots[instance.RootSlot];
        if (!root.Exists || _bepu.IsAwake(root.Body.Handle))
        {
            if (wasAsleep) instance.StillTime = 0f;
            return false;
        }

        var pushBepu = _bepu.PushAt(_bepu.GetPose(root.Body.Handle).Position);
        if (!wasAsleep) instance.RestPush = pushBepu;
        else if (Vector3.DistanceSquared(pushBepu, instance.RestPush) > WakingPush * WakingPush)
        {
            _bepu.Wake(root.Body.Handle);
            instance.StillTime = 0f;
            return false;
        }

        if (rig.Has<DeadComponent>()) ragdoll.Consciousness = 0f;
        foreach (var slot in instance.Slots) slot.HasPrev = false;
        ragdoll.Asleep = true;
        return true;
    }

    private bool LiesStill(RagdollInstance instance, in RagdollComponent ragdoll, float dt)
    {
        bool still = Sleeping && !ragdoll.HoldRoot && ragdoll.Mode == RagdollMode.Limp && ragdoll.PhysicsWeight >= 1f && instance.RootSlot >= 0;
        if (still)
        {
            foreach (var slot in instance.Slots)
            {
                if (!slot.Exists) continue;
                var v = _bepu.GetVelocity(slot.Body.Handle);
                if (v.Linear.LengthSquared() < StillSpeed * StillSpeed && v.Angular.LengthSquared() < StillSpin * StillSpin) continue;
                still = false;
                break;
            }
        }
        still = still && _bepu.PushAt(_bepu.GetPose(instance.Slots[instance.RootSlot].Body.Handle).Position).Length() >= LeastRestingPull;
        instance.StillTime = still ? instance.StillTime + dt : 0f;
        return instance.StillTime >= StillSeconds;
    }
}
