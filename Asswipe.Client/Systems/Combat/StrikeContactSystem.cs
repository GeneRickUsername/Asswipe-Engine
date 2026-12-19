using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Combat;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Strike contact. When a fist or foot lands, where it met the target is kept (in the target's frame, so it moves with it)
/// until the move ends. AttackAnimationSystem stops the limb there plus the follow-through depth
/// (<see cref="StrikeContactConfigComponent"/>), so at close range the strike lands on the body and drives a little into it
/// instead of reaching through it.
/// </summary>
public sealed class StrikeContactSystem : EntitySystem
{
    /// <summary>Most contacts kept at once; the table is cleared past this (stale entries of despawned fighters).</summary>
    private const int MaxContacts = 256;

    [Dependency] private DamageSystem _damage = default!;

    private readonly record struct Contact(Entity Target, Vector3 Local, Vector3 Direction);
    private readonly Dictionary<Entity, Contact> _contacts = new();

    public static StrikeContactConfigComponent Config(Entity e) =>
        SkeletonHierarchy.IsAlive(e) && e.Has<StrikeContactConfigComponent>() ? e.Get<StrikeContactConfigComponent>() : new StrikeContactConfigComponent();

    /// <summary>How far past the point of contact <paramref name="attacker"/>'s strike drives (m).</summary>
    public float FollowThroughDepth(Entity attacker) => Config(attacker).FollowThroughDepth;

    /// <summary>Where the current strike met its target (world), and the strike's direction; false when it has not landed.</summary>
    public bool TryContact(Entity attacker, out Vector3D<double> point, out Vector3 direction)
    {
        point = default; direction = default;
        if (!_contacts.TryGetValue(attacker, out var c) || !SkeletonHierarchy.IsAlive(c.Target) || !c.Target.Has<TransformComponent>()) return false;
        if (!attacker.Has<CombatActionComponent>() || attacker.Get<CombatActionComponent>().State is not (CombatActionState.Active or CombatActionState.Recovery))
            return false;
        var t = c.Target.Get<TransformComponent>();
        point = t.Position + Vector3.Transform(c.Local, t.Rotation).ToDouble();
        direction = c.Direction;
        return true;
    }

    public static bool Guarding(Entity target) =>
        target.Has<CombatActionComponent>() && target.Get<CombatActionComponent>().Blocking;

    /// <summary>
    /// Keeps where a strike met its target: the front of what it hit on the line the fist (or foot) travels, found by a
    /// thin cast along the strike from behind the tip (the sweep's own hit point can be anywhere along the forearm).
    /// </summary>
    public void Record(Entity attacker, in CharacterRayHit hit, Vector3D<double> tip, Vector3 direction)
    {
        Entity target = hit.Target;
        Vector3D<double> point = hit.Point;
        var cfg = Config(attacker);
        var origin = tip - (direction * cfg.CastBackoff).ToDouble();
        if (_damage.Raycast(origin, direction, cfg.CastLength, out var surface, attacker, cfg.CastRadius, Guarding(target) ? null : CombatActionSystem.IsBody) && surface.Target == target)
            point = surface.Point;
        Record(attacker, target, point, direction);
    }

    public void Record(Entity attacker, Entity target, Vector3D<double> point, Vector3 direction)
    {
        if (!target.Has<TransformComponent>()) return;
        var t = target.Get<TransformComponent>();
        Vector3 local = Vector3.Transform((point - t.Position).ToFloat(), Quaternion.Inverse(t.Rotation));
        _contacts[attacker] = new Contact(target, local, direction);
        if (_contacts.Count > MaxContacts) _contacts.Clear();
    }

    public void Clear(Entity e) => _contacts.Remove(e);
}
