using System.Numerics;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Constraints;

namespace Asswipe.Systems.Physics;

/// <summary>Constraint handles of one ragdoll joint (any of them may be absent, depending on the joint kind).</summary>
public sealed class RagdollJointHandles
{
    public ConstraintHandle? Socket;
    public ConstraintHandle? Swing;
    public ConstraintHandle? Twist;
    public ConstraintHandle? Hinge;
    public ConstraintHandle? Weld;
    public ConstraintHandle? Servo;

    public IEnumerable<ConstraintHandle> All()
    {
        if (Socket is { } a) yield return a;
        if (Swing is { } b) yield return b;
        if (Twist is { } c) yield return c;
        if (Hinge is { } d) yield return d;
        if (Weld is { } e) yield return e;
        if (Servo is { } f) yield return f;
    }
}

/// <summary>A physics body made from a <see cref="BoneColliderDefinition"/>.</summary>
public struct ColliderBody
{
    public BodyHandle Handle;
    public TypedIndex Shape;
    public BodyInertia Inertia;
    public float Mass;
    public bool Kinematic;
}

/// <summary>
/// Ragdoll body/joint API on top of the shared simulation. All poses here are world-space floats (the same space
/// RigidBodyComponent bodies use; the origin shift system keeps the active area near the origin).
/// </summary>
public sealed partial class BepuPhysicsSystem
{
    private int _nextCollisionGroup = 1;

    public Simulation Simulation => _physics.Simulation;

    /// <summary>A fresh group id: bodies sharing it never collide with each other.</summary>
    public int AllocateCollisionGroup() => Interlocked.Increment(ref _nextCollisionGroup);

    // ---------------------------------------------------------------------------------------------------------
    // Bodies
    // ---------------------------------------------------------------------------------------------------------

    public ColliderBody AddColliderBody(BoneColliderDefinition def, in RigidPose pose, float mass, bool kinematic, int collisionGroup, float speculativeMargin = 0.02f)
    {
        mass = MathF.Max(mass, 0.05f);
        TypedIndex shapeIndex;
        BodyInertia inertia;
        float r = BoneColliderMath.ScaledRadius(def);

        switch (def.Shape)
        {
            case ColliderShapeKind.Sphere:
            {
                var shape = new Sphere(r);
                shapeIndex = _physics.Simulation.Shapes.Add(shape);
                inertia = shape.ComputeInertia(mass);
                break;
            }
            case ColliderShapeKind.Box:
            {
                var size = BoneColliderMath.ScaledSize(def);
                var shape = new Box(size.X, size.Y, size.Z);
                shapeIndex = _physics.Simulation.Shapes.Add(shape);
                inertia = shape.ComputeInertia(mass);
                break;
            }
            case ColliderShapeKind.Cylinder:
            {
                var shape = new Cylinder(r, MathF.Max(0.01f, BoneColliderMath.ScaledLength(def)));
                shapeIndex = _physics.Simulation.Shapes.Add(shape);
                inertia = shape.ComputeInertia(mass);
                break;
            }
            default:
            {
                var shape = new Capsule(r, MathF.Max(0.001f, BoneColliderMath.ScaledLength(def)));
                shapeIndex = _physics.Simulation.Shapes.Add(shape);
                inertia = shape.ComputeInertia(mass);
                break;
            }
        }

        var collidable = new CollidableDescription(shapeIndex, speculativeMargin);
        var activity = new BodyActivityDescription(0.01f);
        var description = kinematic
            ? BodyDescription.CreateKinematic(pose, collidable, activity)
            : BodyDescription.CreateDynamic(pose, inertia, collidable, activity);

        BodyHandle handle = _physics.Simulation.Bodies.Add(description);
        _physics.CollisionGroups.Set(handle, collisionGroup);
        return new ColliderBody { Handle = handle, Shape = shapeIndex, Inertia = inertia, Mass = mass, Kinematic = kinematic };
    }

    public void RemoveColliderBody(ref ColliderBody body)
    {
        if (_physics.Simulation.Bodies.BodyExists(body.Handle))
        {
            _physics.CollisionGroups.Clear(body.Handle);
            _physics.Simulation.Bodies.Remove(body.Handle);
        }
        _physics.Simulation.Shapes.RemoveAndDispose(body.Shape, _physics.BufferPool);
    }

    public void SetKinematic(ref ColliderBody body, bool kinematic)
    {
        if (body.Kinematic == kinematic || !_physics.Simulation.Bodies.BodyExists(body.Handle)) return;
        var reference = _physics.Simulation.Bodies[body.Handle];
        if (kinematic) reference.BecomeKinematic();
        else reference.SetLocalInertia(body.Inertia);
        reference.Awake = true;
        body.Kinematic = kinematic;
    }

    public RigidPose GetPose(BodyHandle handle) => _physics.Simulation.Bodies[handle].Pose;

    public BodyVelocity GetVelocity(BodyHandle handle) => _physics.Simulation.Bodies[handle].Velocity;

    public void SetVelocity(BodyHandle handle, in BodyVelocity velocity)
    {
        var reference = _physics.Simulation.Bodies[handle];
        reference.Velocity = velocity;
        reference.Awake = true;
    }

    public void Teleport(BodyHandle handle, in RigidPose pose)
    {
        var reference = _physics.Simulation.Bodies[handle];
        reference.Pose = pose;
        reference.Awake = true;
    }

    /// <summary>
    /// Kinematic bodies: sets the velocity that moves the body onto <paramref name="target"/> over the next step, so contacts
    /// see real motion instead of a teleport. Snaps when the gap is too big to be motion (spawns, origin shifts).
    /// </summary>
    public void DriveKinematic(BodyHandle handle, in RigidPose target, float dt)
    {
        var reference = _physics.Simulation.Bodies[handle];
        if (dt <= 1e-5f || Vector3.DistanceSquared(reference.Pose.Position, target.Position) > 4f)
        {
            reference.Pose = target;
            reference.Velocity = default;
            reference.Awake = true;
            return;
        }

        Vector3 linear = (target.Position - reference.Pose.Position) / dt;
        Quaternion delta = Quaternion.Concatenate(Quaternion.Inverse(reference.Pose.Orientation), target.Orientation);
        if (delta.W < 0f) delta = -delta;
        Vector3 axis = new(delta.X, delta.Y, delta.Z);
        float sinHalf = axis.Length();
        Vector3 angular = sinHalf > 1e-6f ? axis / sinHalf * (2f * MathF.Atan2(sinHalf, delta.W) / dt) : Vector3.Zero;

        reference.Velocity = new BodyVelocity(linear, angular);
        reference.Awake = true;
    }

    /// <summary>True when the body has at least one contact constraint (it touches something this step).</summary>
    public bool HasContact(BodyHandle handle)
    {
        var sim = _physics.Simulation;
        var constraints = sim.Bodies[handle].Constraints;
        for (int i = 0; i < constraints.Count; i++)
        {
            int typeId = sim.Solver.HandleToConstraint[constraints[i].ConnectingConstraintHandle.Value].TypeId;
            if (BepuPhysics.CollisionDetection.NarrowPhase.IsContactConstraintType(typeId)) return true;
        }
        return false;
    }

    /// <summary>Gravity acceleration at a point (planets, or the flat fallback).</summary>
    public Vector3 GravityAt(Vector3 position) => _physics.GravityCallbacks.GravityAt(position);

    public void ApplyImpulse(BodyHandle handle, Vector3 impulse, Vector3 worldPoint)
    {
        var reference = _physics.Simulation.Bodies[handle];
        reference.ApplyImpulse(impulse, worldPoint - reference.Pose.Position);
        reference.Awake = true;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Joints
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Connects <paramref name="child"/> to <paramref name="parent"/> at <paramref name="pivot"/> (the child bone's head).
    /// <paramref name="childBoneRotation"/> is the child bone's world rotation, the frame
    /// <see cref="BoneJointDefinition.HingeAxis"/> is expressed in. Limits are measured from the skeleton's rest pose when
    /// <paramref name="restRelative"/> is given (the child body's rest orientation in the parent body's frame), so they
    /// mean the same whatever pose the ragdoll starts in; without it, from the bodies' current poses.
    /// </summary>
    public RagdollJointHandles AddRagdollJoint(BodyHandle parent, BodyHandle child, Vector3 pivot, Quaternion childBoneRotation, BoneJointDefinition joint,
        Quaternion? restRelative = null)
    {
        var sim = _physics.Simulation;
        RigidPose a = sim.Bodies[parent].Pose, b = sim.Bodies[child].Pose;
        Quaternion invA = Quaternion.Inverse(a.Orientation), invB = Quaternion.Inverse(b.Orientation);
        // Where the child body would be if the joint were at rest, with the parent where it is now.
        Quaternion bRest = restRelative is { } rel && float.IsFinite(rel.X) && rel.LengthSquared() > 0.5f
            ? Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(rel), a.Orientation))
            : b.Orientation;
        Quaternion invBRest = Quaternion.Inverse(bRest);
        var handles = new RagdollJointHandles();
        var rigid = new SpringSettings(30f, 1f);

        if (joint.Kind == RagdollJointKind.Fixed)
        {
            handles.Weld = sim.Solver.Add(parent, child, new Weld
            {
                LocalOffset = Vector3.Transform(b.Position - a.Position, invA),
                LocalOrientation = Quaternion.Concatenate(b.Orientation, invA),
                SpringSettings = rigid
            });
            return handles;
        }

        handles.Socket = sim.Solver.Add(parent, child, new BallSocket
        {
            LocalOffsetA = Vector3.Transform(pivot - a.Position, invA),
            LocalOffsetB = Vector3.Transform(pivot - b.Position, invB),
            SpringSettings = rigid
        });

        // Basis (Z = twist axis) for a twist limit about a world axis (at rest), identical in both bodies at rest.
        (Quaternion BasisA, Quaternion BasisB) TwistBases(Vector3 worldAxis)
        {
            Quaternion world = global::QuaternionExtensions.CreateFromTwoVectors(Vector3.UnitZ, Vector3.Normalize(worldAxis));
            return (Quaternion.Normalize(Quaternion.Concatenate(world, invA)), Quaternion.Normalize(Quaternion.Concatenate(world, invBRest)));
        }

        if (joint.Kind == RagdollJointKind.Hinge)
        {
            Vector3 axisWorld = Vector3.Normalize(Vector3.Transform(joint.HingeAxis.LengthSquared() > 1e-8f ? joint.HingeAxis : Vector3.UnitX, childBoneRotation));
            Vector3 axisLocalB = Vector3.Transform(axisWorld, invB);       // fixed in the child body
            Vector3 axisRest = Vector3.Transform(axisLocalB, bRest);       // where it lies at rest
            handles.Hinge = sim.Solver.Add(parent, child, new AngularHinge
            {
                LocalHingeAxisA = Vector3.Transform(axisRest, invA),
                LocalHingeAxisB = axisLocalB,
                SpringSettings = rigid
            });
            axisWorld = axisRest;
            var (basisA, basisB) = TwistBases(axisWorld);
            handles.Twist = sim.Solver.Add(parent, child, new TwistLimit
            {
                LocalBasisA = basisA,
                LocalBasisB = basisB,
                MinimumAngle = joint.HingeMinDegrees * MathF.PI / 180f,
                MaximumAngle = joint.HingeMaxDegrees * MathF.PI / 180f,
                SpringSettings = rigid
            });
        }
        else // Ball
        {
            // Swing measured around the child body's long axis (its local +Y), relative to where it rests in the parent.
            Vector3 axisWorld = Vector3.Transform(Vector3.UnitY, bRest);
            handles.Swing = sim.Solver.Add(parent, child, new SwingLimit
            {
                AxisLocalA = Vector3.Transform(axisWorld, invA),
                AxisLocalB = Vector3.UnitY,
                MaximumSwingAngle = Math.Clamp(joint.SwingLimitDegrees, 1f, 179f) * MathF.PI / 180f,
                SpringSettings = rigid
            });
            var (basisA, basisB) = TwistBases(axisWorld);
            handles.Twist = sim.Solver.Add(parent, child, new TwistLimit
            {
                LocalBasisA = basisA,
                LocalBasisB = basisB,
                MinimumAngle = joint.TwistMinDegrees * MathF.PI / 180f,
                MaximumAngle = joint.TwistMaxDegrees * MathF.PI / 180f,
                SpringSettings = rigid
            });
        }

        // Muscle: starts relaxed; RagdollSystem sets its target and strength every step.
        handles.Servo = sim.Solver.Add(parent, child, new AngularServo
        {
            TargetRelativeRotationLocalA = Quaternion.Concatenate(b.Orientation, invA),
            SpringSettings = new SpringSettings(12f, 1f),
            ServoSettings = new ServoSettings(float.MaxValue, 0f, 0f)
        });

        return handles;
    }

    /// <summary>
    /// Pose matching: drives the child towards <paramref name="targetRelative"/> (child orientation in the parent body's frame)
    /// with at most <paramref name="maxTorque"/> N·m. Zero torque is a limp joint.
    /// </summary>
    public void SetJointMotor(RagdollJointHandles joint, Quaternion targetRelative, float maxTorque, float frequency = 12f)
    {
        if (joint.Servo is not { } servo) return;
        _physics.Simulation.Solver.ApplyDescription(servo, new AngularServo
        {
            TargetRelativeRotationLocalA = Quaternion.Normalize(targetRelative),
            SpringSettings = new SpringSettings(MathF.Max(1f, frequency), 1f),
            ServoSettings = new ServoSettings(float.MaxValue, 0f, MathF.Max(0f, maxTorque))
        });
    }

    public void RemoveRagdollJoint(RagdollJointHandles joint)
    {
        foreach (var handle in joint.All())
            if (_physics.Simulation.Solver.ConstraintExists(handle))
                _physics.Simulation.Solver.Remove(handle);
    }

    /// <summary>One-body servo that keeps a body's orientation near <paramref name="target"/> (active ragdoll balance).</summary>
    public ConstraintHandle AddBalanceServo(BodyHandle body, Quaternion target, float maxTorque) =>
        _physics.Simulation.Solver.Add(body, new OneBodyAngularServo
        {
            TargetOrientation = Quaternion.Normalize(target),
            SpringSettings = new SpringSettings(6f, 1f),
            ServoSettings = new ServoSettings(float.MaxValue, 0f, MathF.Max(0f, maxTorque))
        });

    public void SetBalanceServo(ConstraintHandle handle, Quaternion target, float maxTorque) =>
        _physics.Simulation.Solver.ApplyDescription(handle, new OneBodyAngularServo
        {
            TargetOrientation = Quaternion.Normalize(target),
            SpringSettings = new SpringSettings(6f, 1f),
            ServoSettings = new ServoSettings(float.MaxValue, 0f, MathF.Max(0f, maxTorque))
        });

    public void RemoveConstraint(ConstraintHandle handle)
    {
        if (_physics.Simulation.Solver.ConstraintExists(handle))
            _physics.Simulation.Solver.Remove(handle);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Statics (editor test floors)
    // ---------------------------------------------------------------------------------------------------------

    public StaticHandle AddStaticBox(Vector3 center, Vector3 size)
    {
        var shape = _physics.Simulation.Shapes.Add(new Box(size.X, size.Y, size.Z));
        return _physics.Simulation.Statics.Add(new StaticDescription(center, shape));
    }

    /// <summary>A rotated static box (map geometry).</summary>
    public StaticHandle AddStaticBox(Vector3 center, Quaternion rotation, Vector3 size)
    {
        var shape = _physics.Simulation.Shapes.Add(new Box(size.X, size.Y, size.Z));
        return _physics.Simulation.Statics.Add(new StaticDescription(new RigidPose(center, Quaternion.Normalize(rotation)), shape));
    }

    public void RemoveStatic(StaticHandle handle)
    {
        if (!_physics.Simulation.Statics.StaticExists(handle)) return;
        var shape = _physics.Simulation.Statics[handle].Shape;
        _physics.Simulation.Statics.Remove(handle);
        _physics.Simulation.Shapes.RemoveAndDispose(shape, _physics.BufferPool);
    }
}
