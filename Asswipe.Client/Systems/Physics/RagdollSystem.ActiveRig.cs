using System.Numerics;
using Silk.NET.Maths;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using BepuPhysics;

namespace Asswipe.Systems.Physics;

/// <summary>
/// The active-ragdoll balance's view of a rig (<see cref="ActiveRagdollRigComponent"/>): which body and servo each joint
/// has, and the frames the balance systems map their world targets through.
/// </summary>
public sealed partial class RagdollSystem
{
    /// <summary>Joint servo spring frequency (Hz) when no balance asks for another.</summary>
    public float MotorFrequency { get; set; } = 12f;

    /// <summary>The balance joint a body is the child of, by bone name (-1: none).</summary>
    public static int ActiveJointOf(string bone) => bone switch
    {
        "hips" => (int)ActiveRagdollJoint.Pelvis,
        "spine" => (int)ActiveRagdollJoint.Spine,
        "chest" => (int)ActiveRagdollJoint.Chest,
        "neck" => (int)ActiveRagdollJoint.Neck,
        "head" => (int)ActiveRagdollJoint.Head,
        "upper_arm.L" => (int)ActiveRagdollJoint.ShoulderL,
        "forearm.L" => (int)ActiveRagdollJoint.ElbowL,
        "hand.L" => (int)ActiveRagdollJoint.WristL,
        "upper_arm.R" => (int)ActiveRagdollJoint.ShoulderR,
        "forearm.R" => (int)ActiveRagdollJoint.ElbowR,
        "hand.R" => (int)ActiveRagdollJoint.WristR,
        "thigh.L" => (int)ActiveRagdollJoint.HipL,
        "shin.L" => (int)ActiveRagdollJoint.KneeL,
        "foot.L" => (int)ActiveRagdollJoint.AnkleL,
        "thigh.R" => (int)ActiveRagdollJoint.HipR,
        "shin.R" => (int)ActiveRagdollJoint.KneeR,
        "foot.R" => (int)ActiveRagdollJoint.AnkleR,
        _ => -1
    };

    /// <summary>The bone each balance joint's body hangs off.</summary>
    public static string BoneOf(ActiveRagdollJoint joint) => joint switch
    {
        ActiveRagdollJoint.Pelvis => "hips",
        ActiveRagdollJoint.Spine => "spine",
        ActiveRagdollJoint.Chest => "chest",
        ActiveRagdollJoint.Neck => "neck",
        ActiveRagdollJoint.Head => "head",
        ActiveRagdollJoint.ShoulderL => "upper_arm.L",
        ActiveRagdollJoint.ElbowL => "forearm.L",
        ActiveRagdollJoint.WristL => "hand.L",
        ActiveRagdollJoint.ShoulderR => "upper_arm.R",
        ActiveRagdollJoint.ElbowR => "forearm.R",
        ActiveRagdollJoint.WristR => "hand.R",
        ActiveRagdollJoint.HipL => "thigh.L",
        ActiveRagdollJoint.KneeL => "shin.L",
        ActiveRagdollJoint.AnkleL => "foot.L",
        ActiveRagdollJoint.HipR => "thigh.R",
        ActiveRagdollJoint.KneeR => "shin.R",
        ActiveRagdollJoint.AnkleR => "foot.R",
        _ => ""
    };

    public RagdollInstance? InstanceOf(Entity rig) => _instances.TryGetValue(rig, out var i) ? i : null;

    /// <summary>Fills the rig's <see cref="ActiveRagdollRigComponent"/> handles from the bodies this step built.</summary>
    private void BindActiveRig(Entity rig, RagdollInstance instance)
    {
        if (!rig.Has<ActiveRagdollRigComponent>()) return;
        ref var active = ref rig.Get<ActiveRagdollRigComponent>();
        if (active.Has == null) active = ActiveRagdollRigComponent.Create() with { Balancing = active.Balancing };
        Array.Clear(active.Has);
        if (rig.Get<RagdollComponent>().Mode == RagdollMode.Limp)
        {
            active.Bound = false;
            return;
        }
        bool any = false;
        foreach (var slot in instance.Slots)
        {
            if (slot.ActiveJoint < 0 || !slot.Exists || slot.Body.Kinematic || !_bepu.BodyExists(slot.Body.Handle)) continue;
            active.Bodies[slot.ActiveJoint] = slot.Body.Handle;
            if (slot.ActiveJoint == (int)ActiveRagdollJoint.Pelvis)
            {
                if (instance.Balance is { } upright) active.Servos[slot.ActiveJoint] = upright;
            }
            else if (slot.Joint?.Servo is { } servo) active.Servos[slot.ActiveJoint] = servo;
            active.Has[slot.ActiveJoint] = true;
            any = true;
        }
        active.Bound = any && active.Has[(int)ActiveRagdollJoint.Pelvis];
    }

    /// <summary>
    /// The pelvis' physical pose (its body) and animated pose (the posed hips bone now), both as the hips collider's frame, as the simulation counts places.
    /// A world point the physical body should reach maps into the animated skeleton (where FABRIK solves) as
    /// <c>animated · physical⁻¹ · point</c>: same place relative to the pelvis.
    /// </summary>
    public bool TryGetPoseFrames(Entity rig, out RigidPose physical, out RigidPose animated)
    {
        physical = default; animated = default;
        if (!_instances.TryGetValue(rig, out var instance) || instance.RootSlot < 0) return false;
        var root = instance.Slots[instance.RootSlot];
        if (!root.Exists || root.Body.Kinematic || !_bepu.BodyExists(root.Body.Handle) || !SkeletonHierarchy.IsAlive(root.Bone)) return false;
        physical = _bepu.GetLocalPose(root.Body.Handle);
        var world = root.Bone.Get<TransformComponent>().WorldMatrix;
        var pose = BoneColliderMath.GetWorldPose(world.GetTranslation(), BoneColliderMath.ExtractRotation(world), root.Def);
        animated = new RigidPose(_bepu.In(pose.Center), pose.Rotation);
        return true;
    }

    /// <summary>A physical world point in the animated skeleton's frame (see <see cref="TryGetPoseFrames"/>).</summary>
    public static Vector3 ToAnimated(in RigidPose physical, in RigidPose animated, Vector3 point) =>
        animated.Position + Vector3.Transform(Vector3.Transform(point - physical.Position, Quaternion.Inverse(physical.Orientation)), animated.Orientation);

    /// <summary>A physical world rotation in the animated skeleton's frame.</summary>
    public static Quaternion ToAnimated(in RigidPose physical, in RigidPose animated, Quaternion rotation) =>
        Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Concatenate(rotation, Quaternion.Inverse(physical.Orientation)), animated.Orientation));

    /// <summary>Mass-weighted centre and velocity of the rig's dynamic bodies (Bepu local physics frame), and their total mass.</summary>
    public bool TryGetCenterOfMass(Entity rig, out Vector3 center, out Vector3 velocity, out float mass)
    {
        center = velocity = Vector3.Zero; mass = 0f;
        if (!_instances.TryGetValue(rig, out var instance)) return false;
        if (instance.Verlet is { } verlet && verlet.TryGetCenterOfMass(out var worldCom, out velocity, out mass))
        {
            center = _bepu.In(worldCom);
            return true;
        }
        foreach (var slot in instance.Slots)
        {
            if (!slot.Exists || slot.Body.Kinematic || !_bepu.BodyExists(slot.Body.Handle)) continue;
            center += _bepu.GetLocalPose(slot.Body.Handle).Position * slot.Mass;
            velocity += _bepu.GetVelocity(slot.Body.Handle).Linear * slot.Mass;
            mass += slot.Mass;
        }
        if (mass <= 0f) return false;
        center /= mass; velocity /= mass;
        return true;
    }

    /// <summary>Mass-weighted centre (world coordinates) and linear velocity of all simulated bodies (both Bepu and Verlet).</summary>
    public bool TryGetCenterOfMassWorld(Entity rig, out Vector3D<double> worldCenter, out Vector3 velocity, out float mass)
    {
        worldCenter = default; velocity = Vector3.Zero; mass = 0f;
        if (!_instances.TryGetValue(rig, out var instance)) return false;
        if (instance.Verlet is { } verlet)
            return verlet.TryGetCenterOfMass(out worldCenter, out velocity, out mass);
        Vector3D<double> posSum = default;
        Vector3 velSum = Vector3.Zero;
        double mSum = 0.0;
        foreach (var slot in instance.Slots)
        {
            if (!slot.Exists || slot.Body.Kinematic || slot.Mass <= 0f) continue;
            posSum += _bepu.GetPose(slot.Body.Handle).Position * (double)slot.Mass;
            velSum += _bepu.GetVelocity(slot.Body.Handle).Linear * slot.Mass;
            mSum += slot.Mass;
        }
        if (mSum <= 1e-5) return false;
        worldCenter = posSum / mSum;
        velocity = velSum / (float)mSum;
        mass = (float)mSum;
        return true;
    }

    /// <summary>The rig's collision group (its own bodies), 0 when it has none.</summary>
    public int GroupOf(Entity rig) => _instances.TryGetValue(rig, out var i) ? i.Group : 0;

    /// <summary>The point nearest <paramref name="p"/> within <paramref name="radius"/> of the segment a–b (all on the ground plane).</summary>
    public static Vector3 ClampToCapsule(Vector3 p, Vector3 a, Vector3 b, float radius)
    {
        Vector3 ab = b - a;
        float t = ab.LengthSquared() > 1e-8f ? Math.Clamp(Vector3.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f) : 0f;
        Vector3 q = a + ab * t;
        Vector3 off = p - q;
        float len = off.Length();
        return len <= radius ? p : q + off * (radius / len);
    }
}
