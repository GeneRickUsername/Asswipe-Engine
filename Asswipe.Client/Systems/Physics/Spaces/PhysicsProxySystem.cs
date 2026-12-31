using Asswipe.Shared.Systems.Cars;
using BepuPhysics.CollisionDetection;
using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Data.Space;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Space;
using BepuPhysics;
using BepuPhysics.Collidables;
using Silk.NET.Maths;

namespace Asswipe.Systems.Physics.Spaces;

/// <summary>Borrow adjacent geometry during the fixed steps only. Real bodies and their joints
/// remain in one frame until SpaceCrossed moves them together.</summary>
public sealed class PhysicsProxySystem : EntitySystem
{
    [Dependency] private CarDriveSystem _drive = default!;
    [Dependency] private PhysicsContext _physics = default!;
    [Dependency] private ShipSystem _ships = default!;
    [Dependency] private SpaceSystem _spaces = default!;
    private readonly List<CollidableReference> _inside = [], _outside = [];
    private readonly List<BodyHandle> _copies = [];
    private readonly HashSet<BodyHandle> _borrowed = [];
    private readonly List<(BodyHandle Handle, int Slot)> _hulls = [];

    internal void Attach(float dt)
    {
        var sim = _physics.Simulation;
        foreach (int slot in _ships.Slots)
        {
            int parent = _ships.Around(slot);
            if (_ships.HullOf(slot) is not { } hull || _ships.MotionOf(slot) is not { } motion ||
                !_ships.Between(slot, parent, out var pose)) continue;
            var center = _spaces.Map.Middle(slot) + hull.Center.ToDouble();
            var outside = pose.Of(center);
            var extra = new Vector3(1f + ((float)motion.Velocity.Length + motion.Turning.Length() * hull.Half.Length()) * dt);
            PhysicsOverlap.Find(sim, _physics.Places.In(center), hull.Half + extra, _inside);
            PhysicsOverlap.Find(sim, _physics.Places.In(outside), new Vector3(hull.Half.Length()) + extra, _outside);
            // A moving frame can strike a sleeping prop or ragdoll. Its own
            // velocity alone cannot tell us whether the pair is approaching.
            bool moving = motion.Velocity.LengthSquared > 1e-6 || motion.Turning.LengthSquared() > 1e-6f;
            bool inside = NeedsContacts(_inside, moving), around = NeedsContacts(_outside, moving);
            if (!inside && !around) continue;
            if (around) Copy(_inside, pose, slot, motion, true);
            if (inside) Copy(_outside, pose.Back, slot, motion, false);
        }
    }

    private bool NeedsContacts(List<CollidableReference> hits, bool moving)
    {
        foreach (var hit in hits)
            if (hit.Mobility == CollidableMobility.Dynamic && !_physics.CollisionGroups.IsProxy(hit.BodyHandle)
                && (moving || _physics.Simulation.Bodies[hit.BodyHandle].Awake)) return true;
        return false;
    }

    private void Copy(List<CollidableReference> hits, SpacePose map, int slot, ShipMotion motion, bool outward)
    {
        var sim = _physics.Simulation;
        var turn = map.TurnFloat;
        var spin = outward ? Vector3.Transform(motion.Turning, turn) : -motion.Turning;
        foreach (var hit in hits)
        {
            RigidPose source;
            TypedIndex shape;
            BodyVelocity velocity = default;
            if (hit.Mobility == CollidableMobility.Static)
            {
                sim.Statics.GetDescription(hit.StaticHandle, out var description);
                source = description.Pose;
                shape = description.Shape;
            }
            else
            {
                if (_borrowed.Contains(hit.BodyHandle) || _physics.CollisionGroups.IsProxy(hit.BodyHandle)) continue;
                var body = sim.Bodies[hit.BodyHandle];
                source = body.Pose;
                shape = body.Collidable.Shape;
                velocity = body.Velocity;
            }
            if (!shape.Exists) continue;
            var at = _physics.Places.Out(source.Position);
            var to = map.Of(at);
            var pointVelocity = _ships.VelocityAt(slot, outward ? at : to);
            velocity.Linear = outward ? Vector3.Transform(velocity.Linear, turn) + pointVelocity
                : Vector3.Transform(velocity.Linear - pointVelocity, turn);
            velocity.Angular = Vector3.Transform(velocity.Angular, turn) + spin;
            var pose = new RigidPose(_physics.Places.In(to), Quaternion.Normalize(turn * source.Orientation));
            var copy = sim.Bodies.Add(BodyDescription.CreateKinematic(pose, velocity,
                new CollidableDescription(shape, 0.02f), new BodyActivityDescription(-1f)));
            _physics.CollisionGroups.Set(copy, 0, -1, 0, proxy: true);
            if (outward && hit.Mobility == CollidableMobility.Static) _hulls.Add((copy, slot));
            _copies.Add(copy);
            _borrowed.Add(copy);
        }
    }

    internal void CheckImpacts()
    {
        // Ignore broad-phase overlap and resting contact noise. Only an actual
        // contact constraint carrying an impulse can wake the owning space.
        var sim = _physics.Simulation;
        foreach (var (handle, slot) in _hulls)
        {
            var body = sim.Bodies[handle];
            if (!body.Awake) continue;
            var constraints = body.Constraints;
            for (int i = 0; i < constraints.Count; i++)
            {
                var id = constraints[i].ConnectingConstraintHandle;
                if (!NarrowPhase.IsContactConstraintType(sim.Solver.HandleToConstraint[id.Value].TypeId)) continue;
                if (sim.Solver.GetAccumulatedImpulseMagnitudeSquared(id) < 4f) continue;
                _drive.Wake(slot);
                break;
            }
        }
    }

    internal void Detach()
    {
        foreach (var copy in _copies)
        {
            _physics.CollisionGroups.Clear(copy);
            _physics.Simulation.Bodies.Remove(copy);
        }
        _hulls.Clear();
        _copies.Clear();
        _borrowed.Clear();
    }
}
