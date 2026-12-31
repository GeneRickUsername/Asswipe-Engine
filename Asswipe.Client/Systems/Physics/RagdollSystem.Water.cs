using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Components.Body;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Data.Ocean;
using Asswipe.Shared.Events.Combat;
using Asswipe.Shared.Systems.Ocean;

namespace Asswipe.Systems.Physics;

/// <summary>
/// A ragdoll falling into the sea. The water takes its speed over some metres, which doesn't hurt. Only what is too fast for that slaps: a body that
/// goes in along its length can take much more than one that lands flat.
/// </summary>
public sealed partial class RagdollSystem
{
    [Dependency] private BuoyancySystem _buoyancy = default!;
    [Dependency] private SeaSystem _sea = default!;

    /// <summary>Seconds out of the water until going in again counts as another fall.</summary>
    private const float DryTime = 0.5f;

    /// <summary>The root is in the sea, so nothing solid has to hold the body up.</summary>
    public bool Afloat(Entity rig) => _instances.TryGetValue(rig, out var instance) && instance.RootSlot >= 0
        && instance.Slots[instance.RootSlot] is { Exists: true } root && _buoyancy.IsWet(root.Body.Handle);

    private void DetectSlap(RagdollInstance instance, in RagdollComponent ragdoll, float dt)
    {
        instance.DryFor += dt;
        BodySlot? first = null;
        foreach (var slot in instance.Slots)
            if (slot.Exists && !slot.Body.Kinematic && _buoyancy.IsWet(slot.Body.Handle)) { first = slot; break; }
        if (first == null) return;
        bool falls = instance.DryFor > DryTime;
        instance.DryFor = 0f;
        if (!falls || instance.RootSlot < 0 || instance.Slots[instance.RootSlot] is not { Exists: true, HasPrev: true } root) return;
        var at = _bepu.GetPose(first.Body.Handle).Position;
        if (_sea.Into(at, true) is not { } sea) return;

        // How the rest of it was going before the water had it.
        float into = -Vector3.Dot(root.PrevVelocity - sea.Speed, sea.Up);
        var hips = _bepu.GetPose(root.Body.Handle).Position;
        var head = instance.Slots.Find(s => s.Exists && s.Def.Zone == HitZone.Head);
        Vector3 length = head == null ? Vector3.Zero : (_bepu.GetPose(head.Body.Handle).Position - hips).ToFloat();
        float along = length.LengthSquared() > 1e-6f ? MathF.Abs(Vector3.Dot(Vector3.Normalize(length), sea.Up)) : 0f;
        float bears = Buoyancy.Bears(_buoyancy.Rules, along);
        if (into <= bears) return;
        // Flat, the trunk takes it. Otherwise it is what goes in first.
        var hit = along < 0.5f ? root : first;
        Vector3 way = Vector3.Normalize(root.PrevVelocity);
        hit.ImpactCooldown = ImpactCooldown;
        _pendingImpacts.Add(new RagdollImpactEvent(instance.Rig, hit.Def.Bone, hit.Def.Zone, _bepu.GetPose(hit.Body.Handle).Position, way, into, ImpactDamageFor(instance, hit, ragdoll, into, bears), sea.Up));
    }
}
