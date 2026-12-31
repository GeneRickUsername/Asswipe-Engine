using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Animation;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Movement;
using Asswipe.Shared.Components.Physics;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.Systems.Movement;
using Asswipe.Shared.YAML;
using Silk.NET.Maths;

namespace Asswipe.Shared.Physics;

/// <summary>
/// Single authoritative Center of Mass (CoM) calculation shared across animated poses, standing balance,
/// airborne/zero-G pivots, and fall/recovery systems. Always weights by <see cref="RagdollProfilePrototype.Bodies"/>
/// (<see cref="BoneColliderDefinition.MassFraction"/> and collider center offsets) whenever a ragdoll profile is present,
/// so animated CoM matches physical ragdoll CoM 1-to-1 across humanoids and non-humanoid species alike.
/// </summary>
public static class BodyCenterOfMass
{
    public const float EarthGravity = 9.81f;

    /// <summary>Fallback anatomical segment fractions used only when an entity has no <see cref="RagdollProfilePrototype"/>.</summary>
    private static readonly (string Bone, float Weight)[] FallbackWeights =
    [
        ("hips",        0.16f),
        ("spine",       0.15f),
        ("chest",       0.22f),
        ("neck",        0.02f),
        ("head",        0.08f),
        ("thigh.L",     0.095f),
        ("thigh.R",     0.095f),
        ("shin.L",      0.045f),
        ("shin.R",      0.045f),
        ("upper_arm.L", 0.028f),
        ("upper_arm.R", 0.028f),
        ("forearm.L",   0.017f),
        ("forearm.R",   0.017f),
    ];

    /// <summary>Resolves the entity's <see cref="RagdollProfilePrototype"/> if it has one.</summary>
    public static RagdollProfilePrototype? ResolveProfile(Entity rig, PrototypeManager? proto)
    {
        if (proto == null || !SkeletonHierarchy.IsAlive(rig) || !rig.Has<RagdollComponent>()) return null;
        var id = rig.Get<RagdollComponent>().Profile;
        return id.IsValid ? proto.TryIndex<RagdollProfilePrototype>(id.Id!) : null;
    }

    /// <summary>
    /// Computes the mass-weighted Center of Mass in <b>character space</b> from an in-progress pose
    /// (supplied via <paramref name="charMatrixOf"/>, e.g. <c>RigPoseMath.CharMatrix</c>).
    /// </summary>
    public static bool TryComputeFromPose(
        Entity rig,
        RagdollProfilePrototype? profile,
        Func<Entity, Matrix4x4> charMatrixOf,
        out Vector3 charCom,
        out float totalWeight)
    {
        charCom = Vector3.Zero;
        totalWeight = 0f;
        var bones = SkeletonHierarchy.BoneMap(rig);
        if (bones.Count == 0) return false;

        Vector3 sum = Vector3.Zero;
        float weightSum = 0f;

        if (profile != null && profile.Bodies.Count > 0)
        {
            for (int i = 0; i < profile.Bodies.Count; i++)
            {
                var def = profile.Bodies[i];
                float m = MathF.Max(0f, def.MassFraction);
                if (m <= 0f || !bones.TryGetValue(def.Bone, out Entity bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
                Matrix4x4 cm = charMatrixOf(bone);
                // Transform collider center offset into character space using the bone's rotation frame (bone scale ignored, matching BoneColliderMath).
                Quaternion rot = ExtractRotation(cm);
                Vector3 center = cm.Translation + Vector3.Transform(def.Offset, rot);
                if (!IsFinite(center)) continue;
                sum += center * m;
                weightSum += m;
            }
        }

        if (weightSum <= 1e-5f)
        {
            for (int i = 0; i < FallbackWeights.Length; i++)
            {
                var (name, w) = FallbackWeights[i];
                if (!bones.TryGetValue(name, out Entity bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
                Vector3 p = charMatrixOf(bone).Translation;
                if (!IsFinite(p)) continue;
                sum += p * w;
                weightSum += w;
            }
        }

        if (weightSum <= 1e-5f) return false;
        charCom = sum / weightSum;
        totalWeight = weightSum;
        return true;
    }

    /// <summary>
    /// Computes the mass-weighted Center of Mass as a <b>world-space offset from the rig's root position</b>
    /// using committed bone <see cref="TransformComponent.WorldMatrix"/> values (used by <c>BalanceSystem</c>,
    /// <c>GravitySystem</c>, and <c>FloatMovementSystem</c>).
    /// </summary>
    public static bool TryComputeFromWorldSkeleton(
        Entity rig,
        RagdollProfilePrototype? profile,
        out Vector3 worldOffsetFromRoot,
        out float totalWeight)
    {
        worldOffsetFromRoot = Vector3.Zero;
        totalWeight = 0f;
        if (!SkeletonHierarchy.IsAlive(rig) || !rig.Has<TransformComponent>()) return false;
        var bones = SkeletonHierarchy.BoneMap(rig);
        if (bones.Count == 0) return false;

        Vector3D<double> rootPos = rig.Get<TransformComponent>().Position;
        Vector3 sum = Vector3.Zero;
        float weightSum = 0f;

        if (profile != null && profile.Bodies.Count > 0)
        {
            for (int i = 0; i < profile.Bodies.Count; i++)
            {
                var def = profile.Bodies[i];
                float m = MathF.Max(0f, def.MassFraction);
                if (m <= 0f || !bones.TryGetValue(def.Bone, out Entity bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
                var wm = bone.Get<TransformComponent>().WorldMatrix;
                if (wm.M44 == 0.0) continue;
                Vector3 center = (BoneColliderMath.GetWorldPose(wm, def).Center - rootPos).ToFloat();
                if (!IsFinite(center)) continue;
                sum += center * m;
                weightSum += m;
            }
        }

        if (weightSum <= 1e-5f)
        {
            for (int i = 0; i < FallbackWeights.Length; i++)
            {
                var (name, w) = FallbackWeights[i];
                if (!bones.TryGetValue(name, out Entity bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
                var wm = bone.Get<TransformComponent>().WorldMatrix;
                if (wm.M44 == 0.0) continue;
                Vector3 center = (wm.GetTranslation() - rootPos).ToFloat();
                if (!IsFinite(center)) continue;
                sum += center * w;
                weightSum += w;
            }
        }

        if (weightSum <= 1e-5f) return false;
        worldOffsetFromRoot = sum / weightSum;
        totalWeight = weightSum;
        return true;
    }

    /// <summary>
    /// Computes the character's live Center-of-Mass height above the feet along <paramref name="up"/>:
    /// reads the committed mass-weighted skeleton CoM when available, otherwise adapts <paramref name="standingHeight"/>
    /// to crouch, crawl, or roll/flip tuck posture (never stuck at a hardcoded 0.95 m).
    /// </summary>
    public static float LiveCenterHeight(
        Entity body,
        in CombatMovementComponent move,
        Vector3 up,
        PrototypeManager? proto,
        float standingHeight = 0.95f)
    {
        var profile = ResolveProfile(body, proto);
        if (TryComputeFromWorldSkeleton(body, profile, out var offset, out _))
        {
            float h = Vector3.Dot(offset, up);
            if (float.IsFinite(h) && h > 0.15f && h < 2.5f)
                return h;
        }
        return PostureHeightEstimate(in move, standingHeight);
    }

    /// <summary>Posture-scaled CoM height fallback when skeleton matrices are not yet built (e.g. headless server).</summary>
    public static float PostureHeightEstimate(in CombatMovementComponent move, float standingHeight = 0.95f)
    {
        float baseH = Math.Clamp(standingHeight, 0.35f, 2.0f);
        if (move.Mode == MovementMode.Crawl) return baseH * 0.36f;
        if (move.Maneuver is Maneuver.Roll or Maneuver.AirFlip)
            return Math.Clamp(move.RollRadius > 0.1f ? move.RollRadius : baseH * 0.48f, 0.32f, baseH);
        float crouch = Math.Clamp(move.Crouch, 0f, 1f);
        return baseH * (1f - 0.34f * crouch);
    }

    /// <summary>
    /// Dimensionless velocity scaling factor for local gravity ($\sqrt{g / 9.81}$), so fall, tumble, and settle
    /// thresholds scale physically on low-G moons, high-G planets, and ships instead of assuming Earth 9.81 m/s².
    /// </summary>
    public static float GravityVelocityScale(float localGravityMps2) =>
        MathF.Sqrt(Math.Clamp(localGravityMps2, 0.25f, 40f) / EarthGravity);

    /// <summary>Live gravity magnitude (m/s²) acting on <paramref name="rig"/> (falls back to Earth 9.81 only if movement is absent).</summary>
    public static float GravityOf(Entity rig)
    {
        if (SkeletonHierarchy.IsAlive(rig) && rig.Has<CombatMovementComponent>())
            return CombatMovementSystem.GravityOf(rig.Get<CombatMovementComponent>());
        return EarthGravity;
    }

    private static Quaternion ExtractRotation(in Matrix4x4 m)
    {
        Vector3 x = new(m.M11, m.M12, m.M13);
        Vector3 y = new(m.M21, m.M22, m.M23);
        Vector3 z = new(m.M31, m.M32, m.M33);
        float lx = x.Length(), ly = y.Length(), lz = z.Length();
        if (lx < 1e-6f || ly < 1e-6f || lz < 1e-6f) return Quaternion.Identity;
        x /= lx; y /= ly; z /= lz;
        var r = new Matrix4x4(
            x.X, x.Y, x.Z, 0f,
            y.X, y.Y, y.Z, 0f,
            z.X, z.Y, z.Z, 0f,
            0f, 0f, 0f, 1f);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(r));
    }

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
