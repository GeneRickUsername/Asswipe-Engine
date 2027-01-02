using System.Numerics;
using Asswipe.Engine.Extensions;
using Silk.NET.Maths;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Constraints;
using BepuUtilities;

namespace Asswipe.Systems.Physics;

/// <summary>
/// Ragdoll body/joint API on top of the shared simulation. Poses and points here are places in the world;
/// inside the simulation they are floats counted from <see cref="PhysicsPlaces.Origin"/>.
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

    public ColliderBody AddColliderBody(BoneColliderDefinition def, in WorldPose place, float mass, bool kinematic, int collisionGroup, float speculativeMargin = 0.02f,
        int collisionMember = -1, ulong collisionIgnore = 0UL, bool proxy = false)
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

        var pose = _physics.Places.In(place);
        var collidable = new CollidableDescription(shapeIndex, speculativeMargin);
        var activity = new BodyActivityDescription(0.01f);
        var description = kinematic
            ? BodyDescription.CreateKinematic(pose, collidable, activity)
            : BodyDescription.CreateDynamic(pose, inertia, collidable, activity);

        BodyHandle handle = _physics.Simulation.Bodies.Add(description);
        _physics.Places.Put(handle, place);
        _physics.CollisionGroups.Set(handle, collisionGroup, collisionMember, collisionIgnore, proxy);
        return new ColliderBody { Handle = handle, Shape = shapeIndex, Inertia = inertia, Mass = mass, Kinematic = kinematic };
    }

    public void RemoveColliderBody(ref ColliderBody body)
    {
        if (_physics.Simulation.Bodies.BodyExists(body.Handle))
        {
            // A grip still holding it (ArmSelfPreservationSystem) goes with it: Bepu won't remove a body something is still
            // constrained to.
            for (int guard = 0; guard < 64; guard++)
            {
                ref var attached = ref _physics.Simulation.Bodies[body.Handle].Constraints;
                if (attached.Count == 0) break;
                var handle = attached[attached.Count - 1].ConnectingConstraintHandle;
                _grips.Remove(handle);
                _physics.Places.Forget(handle);
                _physics.Simulation.Solver.Remove(handle);
            }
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

    public bool BodyExists(BodyHandle handle) => handle.Value >= 0 && _physics.Simulation.Bodies.BodyExists(handle);

    public WorldPose GetPose(BodyHandle handle) => BodyExists(handle) ? _physics.Places.Of(handle) : new WorldPose(_physics.Places.Origin, Quaternion.Identity);

    /// <summary>A pose as the simulation has it, for sums between bodies: floats, counted from <see cref="PhysicsPlaces.Origin"/>, so only good for this step.</summary>
    public RigidPose GetLocalPose(BodyHandle handle) => BodyExists(handle) ? _physics.Simulation.Bodies[handle].Pose : RigidPose.Identity;

    /// <summary>A place in the world as the simulation counts it, and back.</summary>
    public Vector3 In(in Vector3D<double> world) => _physics.Places.In(world);
    public Vector3D<double> Out(Vector3 local) => _physics.Places.Out(local);
    public Vector3D<double> OriginFor(in Vector3D<double> world) => _physics.Places.OriginFor(world);

    public void Wake(BodyHandle handle) { if (BodyExists(handle)) _physics.Simulation.Awakener.AwakenBody(handle); }

    public BodyVelocity GetVelocity(BodyHandle handle) => BodyExists(handle) ? _physics.Simulation.Bodies[handle].Velocity : default;

    public void SetVelocity(BodyHandle handle, in BodyVelocity velocity)
    {
        if (!BodyExists(handle)) return;
        var reference = _physics.Simulation.Bodies[handle];
        reference.Velocity = ClampVelocity(velocity);
        reference.Awake = true;
    }

    private const float MaxRagdollLinearSpeed = 45f;
    private const float MaxRagdollAngularSpeed = 30f;

    private static BodyVelocity ClampVelocity(in BodyVelocity v)
    {
        Vector3 lin = float.IsFinite(v.Linear.X) && float.IsFinite(v.Linear.Y) && float.IsFinite(v.Linear.Z) ? v.Linear : Vector3.Zero;
        Vector3 ang = float.IsFinite(v.Angular.X) && float.IsFinite(v.Angular.Y) && float.IsFinite(v.Angular.Z) ? v.Angular : Vector3.Zero;
        float linSq = lin.LengthSquared();
        if (linSq > MaxRagdollLinearSpeed * MaxRagdollLinearSpeed) lin *= MaxRagdollLinearSpeed / MathF.Sqrt(linSq);
        float angSq = ang.LengthSquared();
        if (angSq > MaxRagdollAngularSpeed * MaxRagdollAngularSpeed) ang *= MaxRagdollAngularSpeed / MathF.Sqrt(angSq);
        return new BodyVelocity(lin, ang);
    }

    public void Teleport(BodyHandle handle, in WorldPose pose)
    {
        if (!BodyExists(handle)) return;
        if (!double.IsFinite(pose.Position.X) || !double.IsFinite(pose.Position.Y) || !double.IsFinite(pose.Position.Z)) return;
        var reference = _physics.Simulation.Bodies[handle];
        reference.Awake = true;
        var local = _physics.Places.In(pose);
        if (!float.IsFinite(local.Orientation.W) || local.Orientation.LengthSquared() < 1e-6f) local.Orientation = Quaternion.Identity;
        else local.Orientation = Quaternion.Normalize(local.Orientation);
        reference.Pose = local;
        _physics.Places.Put(handle, new WorldPose(pose.Position, local.Orientation));
        reference.UpdateBounds();
    }

    /// <summary>
    /// Kinematic bodies (and dynamic ones driven along the animation, like character proxies): sets the velocity that moves the body onto <paramref name="place"/> over the next step, so contacts
    /// see real motion instead of a teleport. Snaps when the gap is too big to be motion (spawns).
    /// </summary>
    public void DriveKinematic(BodyHandle handle, in WorldPose place, float dt)
    {
        if (!BodyExists(handle)) return;
        var target = _physics.Places.In(place);
        var reference = _physics.Simulation.Bodies[handle];
        if (dt <= 1e-5f || Vector3.DistanceSquared(reference.Pose.Position, target.Position) > 4f)
        {
            reference.Pose = target;
            _physics.Places.Put(handle, place);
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

        reference.Velocity = ClampVelocity(new BodyVelocity(linear, angular));
        reference.Awake = true;
    }

    /// <summary>True when the body has at least one contact constraint (it touches something this step).</summary>
    public bool HasContact(BodyHandle handle)
    {
        if (!BodyExists(handle)) return false;
        var sim = _physics.Simulation;
        var constraints = sim.Bodies[handle].Constraints;
        for (int i = 0; i < constraints.Count; i++)
        {
            int typeId = sim.Solver.HandleToConstraint[constraints[i].ConnectingConstraintHandle.Value].TypeId;
            if (BepuPhysics.CollisionDetection.NarrowPhase.IsContactConstraintType(typeId)) return true;
        }
        return false;
    }

    /// <summary>False once physics has put the body to sleep (with everything jointed to it).</summary>
    public bool IsAwake(BodyHandle handle) => BodyExists(handle) && _physics.Simulation.Bodies[handle].Awake;

    /// <summary>Everything that pushes a body at rest there (m/s²): gravity, wind and a place that moves.</summary>
    public Vector3 PushAt(in Vector3D<double> position) =>
        _physics.GravityCallbacks.GravityAt(position) + _physics.GravityCallbacks.Field.DriftAt(position, Vector3.Zero);

    /// <summary>Gravity acceleration at a point (planets, or the flat fallback).</summary>
    public Vector3 GravityAt(in Vector3D<double> position) => _physics.GravityCallbacks.GravityAt(position);

    public void ApplyImpulse(BodyHandle handle, Vector3 impulse, in Vector3D<double> worldPoint)
    {
        if (!BodyExists(handle)) return;
        if (!float.IsFinite(impulse.X) || !float.IsFinite(impulse.Y) || !float.IsFinite(impulse.Z)) return;
        if (!double.IsFinite(worldPoint.X) || !double.IsFinite(worldPoint.Y) || !double.IsFinite(worldPoint.Z)) return;
        var reference = _physics.Simulation.Bodies[handle];
        reference.ApplyImpulse(impulse, _physics.Places.In(worldPoint) - reference.Pose.Position);
        reference.Velocity = ClampVelocity(reference.Velocity);
        reference.Awake = true;
    }

    // ---------------------------------------------------------------------------------------------------------
    // Joints
    // ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Connects <paramref name="child"/> to <paramref name="parent"/> at <paramref name="place"/> (the child bone's head).
    /// <paramref name="childBoneRotation"/> is the child bone's world rotation, the frame
    /// <see cref="BoneJointDefinition.HingeAxis"/> is expressed in. Limits are measured from the skeleton's rest pose when
    /// <paramref name="restRelative"/> is given (the child body's rest orientation in the parent body's frame), so they
    /// mean the same whatever pose the ragdoll starts in; without it, from the bodies' current poses.
    /// </summary>
    public RagdollJointHandles AddRagdollJoint(BodyHandle parent, BodyHandle child, in Vector3D<double> place, Quaternion childBoneRotation, BoneJointDefinition joint,
        Quaternion? restRelative = null)
    {
        Vector3 pivot = _physics.Places.In(place);
        var sim = _physics.Simulation;
        RigidPose a = sim.Bodies[parent].Pose, b = sim.Bodies[child].Pose;
        Quaternion invA = Quaternion.Inverse(a.Orientation), invB = Quaternion.Inverse(b.Orientation);
        // Where the child body would be if the joint were at rest, with the parent where it is now.
        Quaternion bRest = restRelative is { } rel && float.IsFinite(rel.X) && rel.LengthSquared() > 0.5f
            ? Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Normalize(rel), a.Orientation))
            : b.Orientation;
        Quaternion invBRest = Quaternion.Inverse(bRest);
        var handles = new RagdollJointHandles { Kind = joint.Kind, RestRelative = Quaternion.Normalize(Quaternion.Concatenate(bRest, invA)) };
        var rigid = new SpringSettings(20f, 1f);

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
            handles.HingeAxisLocal = Vector3.Normalize(axisLocalB);
            handles.HingeMin = joint.HingeMinDegrees * MathF.PI / 180f;
            handles.HingeMax = joint.HingeMaxDegrees * MathF.PI / 180f;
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
            handles.SwingMax = Math.Clamp(joint.SwingLimitDegrees, 1f, 179f) * MathF.PI / 180f;
            handles.TwistMin = joint.TwistMinDegrees * MathF.PI / 180f;
            handles.TwistMax = joint.TwistMaxDegrees * MathF.PI / 180f;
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
            ServoSettings = new ServoSettings(16f, 0f, 0f)
        });
        EnablePassive(handles, parent, child, true);
        return handles;
    }

    internal void EnablePassive(RagdollJointHandles handles, BodyHandle parent, BodyHandle child, bool enabled)
    {
        if (enabled == handles.Tension.HasValue) return;
        var solver = _physics.Simulation.Solver;
        if (!enabled)
        {
            if (handles.Tension is { } tension) solver.Remove(tension);
            if (handles.Brake is { } brake) solver.Remove(brake);
            handles.Tension = handles.Brake = null;
            handles.Braking = false;
            handles.AppliedTension = null;
            return;
        }
        // Tension: starts off too; RagdollSystem sets the neutral target and its (small) strength.
        handles.Tension = solver.Add(parent, child, new AngularServo
        {
            TargetRelativeRotationLocalA = handles.RestRelative,
            SpringSettings = new SpringSettings(3f, 1f),
            ServoSettings = new ServoSettings(8f, 0f, 0f)
        });
        handles.Brake = solver.Add(parent, child, new AngularAxisMotor
        {
            LocalAxisA = Vector3.UnitX,
            TargetVelocity = 0f,
            Settings = new MotorSettings(0f, 1f)
        });
    }

    /// <summary>
    /// The soft limit's brake: viscous damping of the joint's relative spin about <paramref name="axisLocalA"/> (unit, in
    /// the parent body's frame: the way toward the stop) at <paramref name="damping"/> (1/s: the share of that spin lost
    /// per second), solved with the joint so it holds within the step. Spin about other axes is left alone. 0 turns it off.
    /// </summary>
    public void SetJointBrake(RagdollJointHandles joint, Vector3 axisLocalA, float damping)
    {
        if (joint.Brake is not { } brake) return;
        bool on = damping > 1e-3f && axisLocalA.LengthSquared() > 0.5f;
        if (!on && !joint.Braking) return;
        joint.Braking = on;
        float maxBrakeTorque = Math.Clamp(damping * 2.5f, 0f, 80f);
        _physics.Simulation.Solver.ApplyDescription(brake, new AngularAxisMotor
        {
            LocalAxisA = on ? Vector3.Normalize(axisLocalA) : Vector3.UnitX,
            TargetVelocity = 0f,
            Settings = on ? new MotorSettings(maxBrakeTorque, damping) : new MotorSettings(0f, 1f)
        });
    }

    /// <summary>
    /// Tissue tension: a weak, well damped pull of the child toward <paramref name="neutralRelative"/> (child orientation in
    /// the parent body's frame) with at most <paramref name="maxTorque"/> NÂ·m, separate from the muscle servo.
    /// </summary>
    public void SetJointTension(RagdollJointHandles joint, Quaternion neutralRelative, float maxTorque, float frequency)
    {
        if (joint.Tension is not { } servo) return;
        if (joint.AppliedTension == (neutralRelative, maxTorque, frequency)) return;
        joint.AppliedTension = (neutralRelative, maxTorque, frequency);
        _physics.Simulation.Solver.ApplyDescription(servo, new AngularServo
        {
            TargetRelativeRotationLocalA = Quaternion.Normalize(neutralRelative),
            SpringSettings = new SpringSettings(MathF.Max(0.5f, frequency), 1f),
            ServoSettings = new ServoSettings(8f, 0f, MathF.Max(0f, maxTorque))
        });
    }

    /// <summary>
    /// Changes how fast <paramref name="child"/> turns relative to <paramref name="parent"/> about the world
    /// <paramref name="axis"/> (unit) by <paramref name="deltaRate"/> rad/s, with an equal and opposite angular impulse on the
    /// parent (unless it is kinematic, or null). Used by the soft joint limits.
    /// </summary>
    public void ChangeRelativeSpin(BodyHandle? parent, BodyHandle child, Vector3 axis, float deltaRate)
    {
        var bodies = _physics.Simulation.Bodies;
        var c = bodies[child];
        c.ComputeInverseInertia(out var invC);
        Symmetric3x3.TransformWithoutOverlap(axis, invC, out var ic);
        float k = Vector3.Dot(axis, ic);
        BodyReference? p = null;
        if (parent is { } ph && bodies.BodyExists(ph) && !bodies[ph].Kinematic)
        {
            p = bodies[ph];
            p.Value.ComputeInverseInertia(out var invP);
            Symmetric3x3.TransformWithoutOverlap(axis, invP, out var ip);
            k += Vector3.Dot(axis, ip);
        }
        if (k <= 1e-9f || !float.IsFinite(deltaRate)) return;
        deltaRate = Math.Clamp(deltaRate, -15f, 15f);
        Vector3 impulse = axis * (deltaRate / k);
        c.ApplyAngularImpulse(impulse);
        c.Velocity = ClampVelocity(c.Velocity);
        c.Awake = true;
        if (p is { } pr) { pr.ApplyAngularImpulse(-impulse); pr.Velocity = ClampVelocity(pr.Velocity); pr.Awake = true; }
    }

    /// <summary>
    /// An internal torque between two bodies (a muscle across a joint): <paramref name="angularImpulse"/> (NÂ·mÂ·s, world) on
    /// <paramref name="a"/> and the opposite on <paramref name="b"/>, so the pair's angular momentum is unchanged. A kinematic
    /// or missing body takes nothing.
    /// </summary>
    public void ApplyInternalAngularImpulse(BodyHandle a, BodyHandle b, Vector3 angularImpulse)
    {
        if (!float.IsFinite(angularImpulse.X) || !float.IsFinite(angularImpulse.Y) || !float.IsFinite(angularImpulse.Z)) return;
        var bodies = _physics.Simulation.Bodies;
        if (bodies.BodyExists(a) && !bodies[a].Kinematic) { var r = bodies[a]; r.ApplyAngularImpulse(angularImpulse); r.Velocity = ClampVelocity(r.Velocity); r.Awake = true; }
        if (bodies.BodyExists(b) && !bodies[b].Kinematic) { var r = bodies[b]; r.ApplyAngularImpulse(-angularImpulse); r.Velocity = ClampVelocity(r.Velocity); r.Awake = true; }
    }

    /// <summary>Adds to a body's velocity (linear and angular, world).</summary>
    public void AddVelocity(BodyHandle handle, Vector3 linear, Vector3 angular)
    {
        var reference = _physics.Simulation.Bodies[handle];
        var v = reference.Velocity;
        reference.Velocity = ClampVelocity(new BodyVelocity(v.Linear + linear, v.Angular + angular));
        reference.Awake = true;
    }

    /// <summary>
    /// Pose matching: drives the child towards <paramref name="targetRelative"/> (child orientation in the parent body's frame)
    /// with at most <paramref name="maxTorque"/> NÂ·m. Zero torque is a limp joint.
    /// </summary>
    internal void EnableMuscle(RagdollJointHandles joint, BodyHandle parent, BodyHandle child, bool enabled)
    {
        if (enabled == joint.Servo.HasValue) return;
        var solver = _physics.Simulation.Solver;
        if (joint.Servo is { } handle)
        {
            solver.Remove(handle);
            joint.Servo = null;
            return;
        }
        joint.Servo = solver.Add(parent, child, new AngularServo
        {
            TargetRelativeRotationLocalA = Quaternion.Identity,
            SpringSettings = new SpringSettings(12f, 1f),
            ServoSettings = new ServoSettings(16f, 0f, 0f)
        });
    }

    public void SetJointMotor(RagdollJointHandles joint, Quaternion targetRelative, float maxTorque, float frequency = 12f, float dampingRatio = 1f)
    {
        if (joint.Servo is not { } servo) return;
        _physics.Simulation.Solver.ApplyDescription(servo, new AngularServo
        {
            TargetRelativeRotationLocalA = Quaternion.Normalize(targetRelative),
            SpringSettings = new SpringSettings(Math.Clamp(frequency, 1f, 20f), MathF.Max(0.2f, dampingRatio)),
            ServoSettings = new ServoSettings(16f, 0f, MathF.Max(0f, maxTorque))
        });
    }

    public void RemoveRagdollJoint(RagdollJointHandles joint)
    {
        foreach (var handle in joint.All())
            if (_physics.Simulation.Solver.ConstraintExists(handle))
                _physics.Simulation.Solver.Remove(handle);
    }

    /// <summary>One-body servo that keeps a body's orientation near <paramref name="target"/> (active ragdoll balance).</summary>
    /// <summary>
    /// A soft tether pulling a point of <paramref name="body"/> (<paramref name="localOffset"/>, body frame) toward a world
    /// target: a grip (a hand on an opponent's collar or wrist). <paramref name="maxForce"/> is the most it pulls with (N),
    /// <paramref name="frequency"/> its stiffness (Hz).
    /// </summary>
    public ConstraintHandle AddTether(BodyHandle body, Vector3 localOffset, in Vector3D<double> target, float maxForce, float frequency = 5f)
    {
        var handle = _physics.Simulation.Solver.Add(body, new OneBodyLinearServo
        {
            LocalOffset = localOffset,
            Target = _physics.Places.In(target),
            SpringSettings = new SpringSettings(MathF.Max(0.5f, frequency), 1f),
            ServoSettings = new ServoSettings(20f, 0f, MathF.Max(0f, maxForce))
        });
        _physics.Places.Tether(handle, target);
        return handle;
    }

    public void SetTether(ConstraintHandle handle, Vector3 localOffset, in Vector3D<double> target, float maxForce, float frequency = 5f)
    {
        if (!_physics.Simulation.Solver.ConstraintExists(handle)) return;
        _physics.Places.Tether(handle, target);
        _physics.Simulation.Solver.ApplyDescription(handle, new OneBodyLinearServo
        {
            LocalOffset = localOffset,
            Target = _physics.Places.In(target),
            SpringSettings = new SpringSettings(MathF.Max(0.5f, frequency), 1f),
            ServoSettings = new ServoSettings(20f, 0f, MathF.Max(0f, maxForce))
        });
    }

    /// <summary>A hand's hold on another body: a ball socket at <paramref name="place"/> between the two.</summary>
    public ConstraintHandle AddGrip(BodyHandle hand, BodyHandle other, in Vector3D<double> place, float frequency = 30f)
    {
        Vector3 worldPoint = _physics.Places.In(place);
        var sim = _physics.Simulation;
        RigidPose a = sim.Bodies[hand].Pose, b = sim.Bodies[other].Pose;
        return sim.Solver.Add(hand, other, new BallSocket
        {
            LocalOffsetA = Vector3.Transform(worldPoint - a.Position, Quaternion.Inverse(a.Orientation)),
            LocalOffsetB = Vector3.Transform(worldPoint - b.Position, Quaternion.Inverse(b.Orientation)),
            SpringSettings = new SpringSettings(MathF.Max(1f, frequency), 1f)
        });
    }

    /// <summary>Size of the impulse a constraint applied in the last step (NÂ·s): divide by the step for its force.</summary>
    public float ConstraintImpulse(ConstraintHandle handle) =>
        _physics?.Simulation != null && _physics.Simulation.Solver.ConstraintExists(handle) ? _physics.Simulation.Solver.GetAccumulatedImpulseMagnitude(handle) : 0f;

    /// <summary>Mass of a dynamic body (kg); infinite for a kinematic one.</summary>
    public float BodyMass(BodyHandle handle)
    {
        var sim = _physics.Simulation;
        if (!sim.Bodies.BodyExists(handle)) return 0f;
        float inv = sim.Bodies[handle].LocalInertia.InverseMass;
        return inv > 0f ? 1f / inv : float.PositiveInfinity;
    }

    public bool ConstraintExists(ConstraintHandle handle) => _physics?.Simulation != null && _physics.Simulation.Solver.ConstraintExists(handle);

    public ConstraintHandle AddBalanceServo(BodyHandle body, Quaternion target, float maxTorque) =>
        _physics.Simulation.Solver.Add(body, new OneBodyAngularServo
        {
            TargetOrientation = Quaternion.Normalize(target),
            SpringSettings = new SpringSettings(6f, 1f),
            ServoSettings = new ServoSettings(16f, 0f, MathF.Max(0f, maxTorque))
        });

    public void SetBalanceServo(ConstraintHandle handle, Quaternion target, float maxTorque, float frequency = 6f) =>
        _physics.Simulation.Solver.ApplyDescription(handle, new OneBodyAngularServo
        {
            TargetOrientation = Quaternion.Normalize(target),
            SpringSettings = new SpringSettings(Math.Clamp(frequency, 0.5f, 16f), 1f),
            ServoSettings = new ServoSettings(16f, 0f, MathF.Max(0f, maxTorque))
        });

    private readonly HashSet<ConstraintHandle> _grips = new();

    /// <summary>Marks a constraint as a grip (a hand holding on), so <see cref="RemoveGrip"/> can tell it is still the same
    /// constraint: one taken away with a removed body leaves its handle free for Bepu to give to the next constraint.</summary>
    public ConstraintHandle TrackGrip(ConstraintHandle handle)
    {
        _grips.Add(handle);
        return handle;
    }

    /// <summary>The grip from <see cref="TrackGrip"/> still holds (not let go, nor taken away with a body).</summary>
    public bool GripHolds(ConstraintHandle handle) => _grips.Contains(handle);

    /// <summary>Lets go of a grip from <see cref="TrackGrip"/>; does nothing if it is already gone.</summary>
    public void RemoveGrip(ConstraintHandle handle)
    {
        if (!_grips.Remove(handle)) return;
        RemoveConstraint(handle);
    }

    public void RemoveConstraint(ConstraintHandle handle)
    {
        _physics.Places.Forget(handle);
        if (_physics.Simulation.Solver.ConstraintExists(handle))
            _physics.Simulation.Solver.Remove(handle);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Statics (editor test floors)
    // ---------------------------------------------------------------------------------------------------------

    public StaticHandle AddStaticBox(in Vector3D<double> center, Vector3 size) => AddStaticBox(center, Quaternion.Identity, size);

    /// <summary>A rotated static box (map geometry).</summary>
    public StaticHandle AddStaticBox(in Vector3D<double> center, Quaternion rotation, Vector3 size)
    {
        var shape = _physics.Simulation.Shapes.Add(new Box(size.X, size.Y, size.Z));
        return _physics.Places.AddStatic(center, Quaternion.Normalize(rotation), shape);
    }

    /// <summary>An exact triangle-mesh static collider (paved roads, hubs, town squares) matching visual geometry 1:1.</summary>
    public StaticHandle AddStaticMesh(in Vector3D<double> position, Quaternion rotation, ReadOnlySpan<Vector3> vertices, ReadOnlySpan<uint> indices)
    {
        int triCount = indices.Length / 3;
        if (triCount <= 0 || vertices.Length < 3) return default;
        var valid = new List<Triangle>(triCount);
        for (int i = 0; i < triCount; i++)
        {
            uint i0 = indices[i * 3 + 0], i1 = indices[i * 3 + 1], i2 = indices[i * 3 + 2];
            if (i0 >= (uint)vertices.Length || i1 >= (uint)vertices.Length || i2 >= (uint)vertices.Length) continue;
            var a = vertices[(int)i0];
            var b = vertices[(int)i1];
            var c = vertices[(int)i2];
            if (Vector3.Cross(b - a, c - a).LengthSquared() < 1e-8f) continue;
            // Bepu's solid side uses reversed winding vs Vulkan CCW triangles (see GroundColliderSystem).
            valid.Add(new Triangle(a, c, b));
        }
        if (valid.Count == 0) return default;
        _physics.BufferPool.Take<Triangle>(valid.Count, out var tris);
        for (int i = 0; i < valid.Count; i++) tris[i] = valid[i];
        var shape = _physics.Simulation.Shapes.Add(new Mesh(tris, Vector3.One, _physics.BufferPool));
        return _physics.Places.AddStatic(position, Quaternion.Normalize(rotation), shape);
    }

    /// <summary>Moves and rotates an existing static collider in place so its physics shape &amp; bounds follow moving geometry (e.g. hinged doors).</summary>
    public void SetStaticPose(StaticHandle handle, in Vector3D<double> position, Quaternion rotation)
    {
        if (!_physics.Simulation.Statics.StaticExists(handle)) return;
        _physics.Places.UpdateStaticPose(handle, position, Quaternion.Normalize(rotation));
    }

    public void RemoveStatic(StaticHandle handle)
    {
        _staticOwners.Remove(handle);
        _piles.Remove(handle);
        if (!_physics.Simulation.Statics.StaticExists(handle)) return;
        var shape = _physics.Simulation.Statics[handle].Shape;
        _physics.Places.RemoveStatic(handle);
        _physics.Simulation.Shapes.RemoveAndDispose(shape, _physics.BufferPool);
    }
}

