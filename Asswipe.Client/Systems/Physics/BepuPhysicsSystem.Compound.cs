using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace Asswipe.Systems.Physics;

/// <summary>A collider set built into one Bepu shape (plain shape for a single centred collider, else a compound).</summary>
public struct CompoundShape
{
    public TypedIndex Shape;
    public BodyInertia Inertia;
    /// <summary>Centre of mass in the entity frame; the body's pose is the entity pose plus this (rotated). Zero for a plain shape.</summary>
    public Vector3 Center;
    public int ShapeCount;
    public bool IsCompound;
}

/// <summary>
/// Several shapes per entity: a <see cref="ColliderSetPrototype"/> becomes one Bepu <see cref="Compound"/> (or
/// <see cref="BigCompound"/> past <see cref="BigCompoundThreshold"/> shapes) on a single body or static. A set with one
/// collider at the entity origin is a plain shape, exactly what a single-shape RigidBody builds.
/// </summary>
public sealed partial class BepuPhysicsSystem
{
    public const int BigCompoundThreshold = 8;

    /// <summary>Builds the shape for <paramref name="defs"/>. Dimensions and offsets are multiplied by <paramref name="entityScale"/>.</summary>
    public CompoundShape BuildCompound(IReadOnlyList<BoneColliderDefinition> defs, float totalMass, Vector3 entityScale, bool dynamic)
    {
        var shapes = _physics.Simulation.Shapes;
        var pool = _physics.BufferPool;
        float massSum = 0f;
        foreach (var d in defs) massSum += MathF.Max(0f, d.MassFraction);
        totalMass = MathF.Max(totalMass, 0.05f);

        // One centred shape: no compound, identical to a single-shape body.
        if (defs.Count == 1 && defs[0].Offset.LengthSquared() < 1e-10f && Quaternion.Dot(NormalizedOrIdentity(defs[0].Rotation), Quaternion.Identity) > 0.99999f)
        {
            var only = Scaled(defs[0], entityScale);
            TypedIndex index = AddConvex(only, out BodyInertia inertia, totalMass);
            return new CompoundShape { Shape = index, Inertia = inertia, ShapeCount = 1 };
        }

        var builder = new CompoundBuilder(pool, shapes, Math.Max(4, defs.Count));
        BepuUtilities.Memory.Buffer<CompoundChild> children;
        Vector3 center;
        BodyInertia compoundInertia = default;
        try
        {
            foreach (var raw in defs)
            {
                var def = Scaled(raw, entityScale);
                var pose = new RigidPose(def.Offset, NormalizedOrIdentity(def.Rotation));
                float weight = massSum > 1e-6f ? totalMass * MathF.Max(0f, def.MassFraction) / massSum : totalMass / defs.Count;
                weight = MathF.Max(weight, 0.001f);
                AddToBuilder(ref builder, def, pose, weight, dynamic);
            }

            if (dynamic) builder.BuildDynamicCompound(out children, out compoundInertia, out center);
            else builder.BuildKinematicCompound(out children, out center);
        }
        finally { builder.Dispose(); }

        bool big = defs.Count > BigCompoundThreshold;
        TypedIndex shape = big
            ? shapes.Add(new BigCompound(children, shapes, pool))
            : shapes.Add(new Compound(children));
        return new CompoundShape { Shape = shape, Inertia = compoundInertia, Center = center, ShapeCount = defs.Count, IsCompound = true };
    }

    private static Quaternion NormalizedOrIdentity(Quaternion q) =>
        q.LengthSquared() > 1e-12f ? Quaternion.Normalize(q) : Quaternion.Identity;

    private static BoneColliderDefinition Scaled(BoneColliderDefinition d, Vector3 s)
    {
        if (s == Vector3.One) return d;
        var c = RagdollAuthoring.Clone(d);
        c.Offset *= s;
        c.Scale *= new Vector3(MathF.Max(0.001f, MathF.Abs(s.X)), MathF.Max(0.001f, MathF.Abs(s.Y)), MathF.Max(0.001f, MathF.Abs(s.Z)));
        return c;
    }

    private static void AddToBuilder(ref CompoundBuilder builder, BoneColliderDefinition def, in RigidPose pose, float weight, bool dynamic)
    {
        float r = BoneColliderMath.ScaledRadius(def);
        switch (def.Shape)
        {
            case ColliderShapeKind.Sphere:
                if (dynamic) builder.Add(new Sphere(r), pose, weight); else builder.AddForKinematic(new Sphere(r), pose, weight);
                break;
            case ColliderShapeKind.Box:
            {
                var s = BoneColliderMath.ScaledSize(def);
                if (dynamic) builder.Add(new Box(s.X, s.Y, s.Z), pose, weight); else builder.AddForKinematic(new Box(s.X, s.Y, s.Z), pose, weight);
                break;
            }
            case ColliderShapeKind.Cylinder:
            {
                var cyl = new Cylinder(r, MathF.Max(0.01f, BoneColliderMath.ScaledLength(def)));
                if (dynamic) builder.Add(cyl, pose, weight); else builder.AddForKinematic(cyl, pose, weight);
                break;
            }
            default:
            {
                var cap = new Capsule(r, MathF.Max(0.001f, BoneColliderMath.ScaledLength(def)));
                if (dynamic) builder.Add(cap, pose, weight); else builder.AddForKinematic(cap, pose, weight);
                break;
            }
        }
    }

    private TypedIndex AddConvex(BoneColliderDefinition def, out BodyInertia inertia, float mass)
    {
        var shapes = _physics.Simulation.Shapes;
        float r = BoneColliderMath.ScaledRadius(def);
        switch (def.Shape)
        {
            case ColliderShapeKind.Sphere: { var s = new Sphere(r); inertia = s.ComputeInertia(mass); return shapes.Add(s); }
            case ColliderShapeKind.Box:
            {
                var sz = BoneColliderMath.ScaledSize(def);
                var s = new Box(sz.X, sz.Y, sz.Z); inertia = s.ComputeInertia(mass); return shapes.Add(s);
            }
            case ColliderShapeKind.Cylinder: { var s = new Cylinder(r, MathF.Max(0.01f, BoneColliderMath.ScaledLength(def))); inertia = s.ComputeInertia(mass); return shapes.Add(s); }
            default: { var s = new Capsule(r, MathF.Max(0.001f, BoneColliderMath.ScaledLength(def))); inertia = s.ComputeInertia(mass); return shapes.Add(s); }
        }
    }

    /// <summary>A dynamic or kinematic body with the collider set's shapes. <paramref name="pose"/> is the entity's pose; the body sits at its centre of mass.</summary>
    public BodyHandle AddCompoundBody(ColliderSetPrototype set, RigidPose pose, Vector3 entityScale, bool kinematic, float speculativeMargin, out Vector3 centerOfMass)
    {
        var built = BuildCompound(set.Colliders, set.Mass, entityScale, dynamic: !kinematic);
        centerOfMass = built.Center;
        var bodyPose = new RigidPose(pose.Position + Vector3.Transform(built.Center, pose.Orientation), pose.Orientation);
        var collidable = new CollidableDescription(built.Shape, speculativeMargin);
        var activity = new BodyActivityDescription(0.01f);
        var description = kinematic
            ? BodyDescription.CreateKinematic(bodyPose, collidable, activity)
            : BodyDescription.CreateDynamic(bodyPose, built.Inertia, collidable, activity);
        return _physics.Simulation.Bodies.Add(description);
    }

    /// <summary>A static collider made of the set's shapes (static meshes). Positions are floats in simulation space.</summary>
    public StaticHandle AddStaticCollider(ColliderSetPrototype set, Vector3 position, Quaternion rotation, Vector3 entityScale)
    {
        var built = BuildCompound(set.Colliders, set.Mass, entityScale, dynamic: false);
        rotation = NormalizedOrIdentity(rotation);
        var pose = new RigidPose(position + Vector3.Transform(built.Center, rotation), rotation);
        return _physics.Simulation.Statics.Add(new StaticDescription(pose, built.Shape));
    }
}
