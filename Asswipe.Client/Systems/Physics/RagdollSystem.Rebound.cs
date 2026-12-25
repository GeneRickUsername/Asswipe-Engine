using System.Numerics;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Physics;
using BepuPhysics;

namespace Asswipe.Systems.Physics;

/// <summary>
/// A falling ragdoll's bounce. The contacts take all the speed out of a body that hits something, and the parts of a
/// ragdoll land one after another, so the bounce is given to the whole body once the surface has stopped it.
/// </summary>
public sealed partial class RagdollSystem
{
    /// <summary>Longest a body may take (s) from first touching a surface to being stopped by it, to still bounce off.</summary>
    public float ReboundTime { get; set; } = 0.25f;

    /// <summary>A body counts as stopped once this share of its speed into the surface, or less, is left.</summary>
    public float ReboundStopped { get; set; } = 0.15f;

    /// <summary>
    /// The velocity the bounce adds to the whole body this frame (zero: none). Read before <see cref="DetectImpacts"/> moves
    /// each part's previous velocity on, and added after it, so the impact is measured without the bounce.
    /// </summary>
    private Vector3 TakeRebound(RagdollInstance instance, in RagdollComponent ragdoll, float dt)
    {
        // A body held up by its balance or its animation is standing, not thrown.
        bool thrown = ragdoll.Mode == RagdollMode.Limp || ragdoll.Mode == RagdollMode.Active && ragdoll.Balance <= 0f && ragdoll.PoseMatch <= 0f;
        if (!thrown) { instance.ReboundTimeLeft = 0f; return Vector3.Zero; }
        if (instance.LastStepTime <= 0f) return Vector3.Zero;

        float mass = 0f;
        Vector3 before = Vector3.Zero, after = Vector3.Zero;
        foreach (var slot in instance.Slots)
        {
            if (!slot.Exists || slot.Body.Kinematic || !slot.HasPrev) continue;
            mass += slot.Mass;
            before += slot.PrevVelocity * slot.Mass;
            after += _bepu.GetVelocity(slot.Body.Handle).Linear * slot.Mass;
        }
        if (mass <= 0f) return Vector3.Zero;
        before /= mass;
        after /= mass;

        if (instance.ReboundTimeLeft <= 0f)
        {
            if (before.Length() <= SurfaceRebound.SoftSpeed || !TryFindStop(instance, out var normal)) return Vector3.Zero;
            float into = -Vector3.Dot(before, normal);
            if (into <= SurfaceRebound.SoftSpeed) return Vector3.Zero;
            instance.ReboundNormal = normal;
            instance.ReboundInto = into;
            instance.ReboundTimeLeft = ReboundTime;
        }
        else instance.ReboundTimeLeft -= dt;

        float away = Vector3.Dot(after, instance.ReboundNormal);
        if (away < -instance.ReboundInto * ReboundStopped) return Vector3.Zero; // still going in
        instance.ReboundTimeLeft = 0f;
        return instance.ReboundNormal * MathF.Max(0f, SurfaceRebound.Speed(instance.ReboundInto) - away);
    }

    /// <summary>Adds a velocity to every simulated part; it is not something a surface did, so impacts don't count it.</summary>
    private void AddVelocity(RagdollInstance instance, Vector3 added)
    {
        foreach (var slot in instance.Slots)
        {
            if (!slot.Exists || slot.Body.Kinematic) continue;
            var velocity = _bepu.GetVelocity(slot.Body.Handle);
            _bepu.SetVelocity(slot.Body.Handle, new BodyVelocity(velocity.Linear + added, velocity.Angular));
            slot.PrevVelocity += added;
        }
    }

    /// <summary>The surface that pushed back hardest on a part of the body this step, if something solid did.</summary>
    private bool TryFindStop(RagdollInstance instance, out Vector3 normal)
    {
        normal = Vector3.Zero;
        BodySlot? hardest = null;
        Vector3 push = Vector3.Zero;
        foreach (var slot in instance.Slots)
        {
            if (!slot.Exists || slot.Body.Kinematic || !slot.HasPrev || !_bepu.HasContact(slot.Body.Handle)) continue;
            var expected = slot.PrevVelocity + _bepu.GravityAt(_bepu.GetPose(slot.Body.Handle).Position) * instance.LastStepTime;
            Vector3 p = _bepu.GetVelocity(slot.Body.Handle).Linear - expected;
            if (p.LengthSquared() * slot.Mass * slot.Mass <= push.LengthSquared() * (hardest?.Mass ?? 0f) * (hardest?.Mass ?? 0f)) continue;
            push = p;
            hardest = slot;
        }
        if (hardest == null || hardest.PrevVelocity.LengthSquared() < 1e-6f) return false;
        return FindSurface(_bepu.GetPose(hardest.Body.Handle).Position, Vector3.Normalize(hardest.PrevVelocity), Vector3.Normalize(push), out normal, out _);
    }
}
