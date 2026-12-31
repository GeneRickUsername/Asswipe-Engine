using System.Numerics;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Systems.Cars;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;
using Silk.NET.Maths;

namespace Asswipe.Systems.Physics.Spaces;

/// <summary>One active chassis in a frame centred at the vehicle origin. The drivetrain
/// integrates external forces, so Bepu only integrates motion and resolves contacts.</summary>
internal sealed class VehicleSpace : IDisposable
{
    private readonly BufferPool _pool = new();
    private readonly Simulation _sim;
    private readonly BodyHandle _body;
    private readonly VehicleContacts _contacts = new();
    private readonly List<BodyHandle> _moving = [];
    private readonly List<StaticHandle> _statics = [];
    private readonly List<TypedIndex> _borrowed = [];
    public readonly CarSpaceSystem.Build Build;
    public readonly int Geometry;
    public bool Used;

    public VehicleSpace(CarSpaceSystem.Build build, int geometry)
    {
        (Build, Geometry) = (build, geometry);
        _sim = Simulation.Create(_pool, new VehicleCallbacks(_contacts), new SimplePoseIntegratorCallbacks(Vector3.Zero, 0, 0), new SolveDescription(6, 1));
        var layout = build.Layout;
        var builder = new CompoundBuilder(_pool, _sim.Shapes, layout.Boxes.Count + build.Body.Fixtures.Count);
        try
        {
            void BoxAt(Vector3 center, Vector3 size, Quaternion turn)
            {
                size = Vector3.Max(size, new Vector3(0.001f));
                builder.Add(new Box(size.X, size.Y, size.Z), new RigidPose(center - layout.Center, turn), 1);
            }
            foreach (var (low, high) in layout.Boxes) BoxAt((low + high) * 0.5f, high - low, Quaternion.Identity);
            foreach (var fixture in build.Body.Fixtures) BoxAt(fixture.Center, fixture.Size, fixture.Turn);
            builder.BuildDynamicCompound(out var children, out var inertia);
            var inverse = layout.InverseInertia;
            inertia.InverseMass = 1f / layout.Mass;
            inertia.InverseInertiaTensor = new()
            {
                XX = inverse.M11, YX = inverse.M21, YY = inverse.M22,
                ZX = inverse.M31, ZY = inverse.M32, ZZ = inverse.M33
            };
            var shape = _sim.Shapes.Add(new BigCompound(children, _sim.Shapes, _pool));
            _body = _sim.Bodies.Add(BodyDescription.CreateDynamic(new RigidPose(Vector3.Zero), inertia,
                new CollidableDescription(shape, 0f, 0.05f, ContinuousDetection.Continuous()), new BodyActivityDescription(-1f)));
        }
        finally { builder.Dispose(); }
    }

    // Compound children index the source shape registry. Flatten them before borrowing
    // their leaves. Mesh and convex hull buffers remain owned by the source simulation.
    public void Borrow(Shapes source, TypedIndex index, RigidPose pose, BodyVelocity velocity, int slot)
    {
        if (!index.Exists) return;
        void Child(CompoundChild child) => Borrow(source, child.ShapeIndex, new RigidPose(
            pose.Position + Vector3.Transform(child.LocalPose.Position, pose.Orientation),
            pose.Orientation * child.LocalPose.Orientation),
            new BodyVelocity(velocity.Linear + Vector3.Cross(velocity.Angular, Vector3.Transform(child.LocalPose.Position, pose.Orientation)), velocity.Angular), slot);
        var shapes = _sim.Shapes;
        TypedIndex shape;
        switch (index.Type)
        {
            case Compound.Id:
                ref var c = ref source.GetShape<Compound>(index.Index);
                for (int i = 0; i < c.ChildCount; i++) Child(c.Children[i]);
                return;
            case BigCompound.Id:
                ref var big = ref source.GetShape<BigCompound>(index.Index);
                for (int i = 0; i < big.ChildCount; i++) Child(big.Children[i]);
                return;
            case Box.Id: shape = shapes.Add(source.GetShape<Box>(index.Index)); break;
            case Mesh.Id: shape = shapes.Add(source.GetShape<Mesh>(index.Index)); break;
            case Sphere.Id: shape = shapes.Add(source.GetShape<Sphere>(index.Index)); break;
            case Cylinder.Id: shape = shapes.Add(source.GetShape<Cylinder>(index.Index)); break;
            case Capsule.Id: shape = shapes.Add(source.GetShape<Capsule>(index.Index)); break;
            case ConvexHull.Id: shape = shapes.Add(source.GetShape<ConvexHull>(index.Index)); break;
            case Triangle.Id: shape = shapes.Add(source.GetShape<Triangle>(index.Index)); break;
            default: return;
        }
        _borrowed.Add(shape);
        if (velocity.Linear == Vector3.Zero && velocity.Angular == Vector3.Zero)
        {
            var handle = _sim.Statics.Add(new StaticDescription(pose, shape));
            _statics.Add(handle);
            if (slot > 0) _contacts.Owners[new CollidableReference(handle)] = slot;
        }
        else
        {
            var handle = _sim.Bodies.Add(BodyDescription.CreateKinematic(pose, velocity,
                new CollidableDescription(shape, 0.02f), new BodyActivityDescription(-1f)));
            _moving.Add(handle);
            if (slot > 0) _contacts.Owners[new CollidableReference(CollidableMobility.Kinematic, handle)] = slot;
        }
    }

    public void Release()
    {
        foreach (var handle in _moving) _sim.Bodies.Remove(handle);
        _moving.Clear();
        _contacts.Owners.Clear();
        foreach (var handle in _statics) _sim.Statics.Remove(handle);
        foreach (var shape in _borrowed) _sim.Shapes.Remove(shape);
        _statics.Clear();
        _borrowed.Clear();
    }

    public bool Step(float dt, ref Vector3 at, ref Quaternion<double> turn, ref Vector3 speed, ref Vector3 spin)
    {
        var body = _sim.Bodies[_body];
        var q = turn.ToFloat();
        body.Pose = new RigidPose(at, q);
        body.Velocity = new BodyVelocity(speed, spin);
        body.UpdateBounds();
        _contacts.Depth = float.NegativeInfinity;
        _contacts.TargetDepth = float.NegativeInfinity;
        _sim.Timestep(dt);
        var impulse = (body.Velocity.Linear - speed) * Build.Layout.Mass;
        if (_contacts.Depth > float.NegativeInfinity && impulse.LengthSquared() > 0.0001f)
            _contacts.Record(Build, q, impulse);
        if (_contacts.TargetDepth > float.NegativeInfinity)
        {
            // Do not send the ground's support force into a vehicle beside us.
            float normalImpulse = Vector3.Dot(impulse, _contacts.Normal);
            if (normalImpulse > 0.01f)
                Build.Body.Reactions.Add(new(_contacts.Target, at + _contacts.TargetOffset,
                    -_contacts.Normal * normalImpulse, null));
        }
        at = body.Pose.Position;
        turn = Quaternion<double>.Normalize(body.Pose.Orientation.ToDouble());
        speed = body.Velocity.Linear;
        spin = body.Velocity.Angular;
        return _contacts.Depth >= -0.002f;
    }

    public void Dispose()
    {
        Release();
        _sim.Dispose();
        _pool.Clear();
    }
}
