using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Audio;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Events.Physics;
using Asswipe.Shared.Physics;
using BepuPhysics;
using Silk.NET.Maths;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Finds loose things that hit something: one that touches something and lost speed that gravity doesn't account for. Raises
/// <see cref="ObjectImpactEvent"/> on it.
///
/// PostPhysics / 48: the simulation has stepped, and the sounds come after.
/// </summary>
public sealed class LooseImpactSystem : EntitySystem
{
    [Dependency] private BepuPhysicsSystem _bepu = default!;
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private SoundSystem _sound = default!;
    [Dependency] private ImpactRulesSystem _impacts = default!;

    public override ExecutionPhase Phase => ExecutionPhase.PostPhysics;
    public override int Order => 48;

    private struct Follow
    {
        public Vector3 Velocity;
        public float Cooldown;
        public int Seen;
    }

    private static readonly QueryDescription Loose = new QueryDescription().WithAll<RigidBodyComponent, TransformComponent>();
    private readonly Dictionary<Entity, Follow> _followed = [];
    private readonly Dictionary<BodyHandle, Entity> _owners = [];
    private readonly List<(Entity Thing, ObjectImpactEvent Impact)> _hits = [];
    /// <summary>Simulated seconds since the last look.</summary>
    private float _stepped;
    private int _look;

    public override void RegisterSystem() => _physics.Stepping += dt => _stepped += dt;

    public override void Update(float deltaTime)
    {
        if (_stepped <= 0f) return;
        float stepped = _stepped;
        _stepped = 0f;
        _look++;
        _owners.Clear();
        Core.World.Query(in Loose, (Entity e, ref RigidBodyComponent body) =>
        {
            if (body.IsCreated) _owners[body.Handle] = e;
        });
        foreach (var (handle, e) in _owners) Look(e, handle, stepped);
        // Far away, asleep or gone: one that comes back starts anew.
        foreach (var (e, follow) in _followed)
            if (follow.Seen != _look) _followed.Remove(e);

        foreach (var (thing, impact) in _hits)
        {
            var ev = impact;
            EventBus.Raise(thing, ref ev);
        }
        _hits.Clear();
    }

    private void Look(Entity e, BodyHandle handle, float stepped)
    {
        var rules = _impacts.Rules;
        var body = _physics.Simulation.Bodies[handle];
        if (body.Kinematic) return;
        var at = _physics.Places.Out(body.Pose.Position);
        if ((at - _sound.Listener).LengthSquared > rules.Range * rules.Range) return;
        Vector3 now = body.Awake ? body.Velocity.Linear : Vector3.Zero;
        // Something new was let go of at rest, or with this speed: neither is a hit.
        bool known = _followed.TryGetValue(e, out var follow);
        Vector3 push = now - follow.Velocity - _bepu.GravityAt(at) * stepped;
        follow.Velocity = now;
        follow.Seen = _look;
        follow.Cooldown = MathF.Max(0f, follow.Cooldown - stepped);
        float speed = push.Length();
        if (known && follow.Cooldown <= 0f && speed >= rules.MinSpeed && _bepu.Touches(handle, out var other))
        {
            follow.Cooldown = rules.Cooldown;
            _hits.Add((e, Hit(body, at, push / speed, speed, other)));
        }
        _followed[e] = follow;
    }

    private ObjectImpactEvent Hit(BodyReference body, in Vector3D<double> at, Vector3 normal, float speed, BodyHandle? other)
    {
        var box = body.BoundingBox;
        float reach = (box.Max - box.Min).Length() * 0.5f, mass = 1f / body.LocalInertia.InverseMass;
        if (other is { } struck)
        {
            var between = (at + _physics.Places.Out(_physics.Simulation.Bodies[struck].Pose.Position)) * 0.5;
            if (_bepu.IsLimb(struck)) return new(ImpactAgainst.Body, Entity.Null, between, normal, speed, mass);
            if (_owners.TryGetValue(struck, out var thing)) return new(ImpactAgainst.Object, thing, between, normal, speed, mass);
        }
        // From its middle toward what pushed it. A push along the ground as well makes that slanted.
        var point = at - (normal * reach).ToDouble();
        if (Core.WorldQuery.RaycastWorld(at, -normal, reach * 2f, out var hit)) (point, normal) = (at - (normal * hit.Distance).ToDouble(), hit.Normal);
        return new(ImpactAgainst.World, Entity.Null, point, normal, speed, mass);
    }

    [Event]
    public void OnDeleted(ref EntityBeforeDeletedEvent ev) => _followed.Remove(ev.Entity);
}
