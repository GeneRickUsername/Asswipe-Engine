using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Systems.Combat;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Physics;
using Silk.NET.Maths;

namespace Asswipe.Client.Graphics.Overlay;

/// <summary>
/// Builds <see cref="OverlayOcclusionTest"/>s for <see cref="OverlayPen"/>: what counts as "a mesh in front of the line".
///
/// <list type="bullet">
/// <item><b>Scene</b>: map boxes and terrain through <see cref="Core.WorldQuery"/> (the same Bepu statics the movement and
/// cameras ray-cast).</item>
/// <item><b>Characters</b>: every rig's bone colliders (its ragdoll profile) through <see cref="DamageSystem.Raycast"/>,
/// the proxies hits and armor use. They wrap the skinned mesh closely, so a line inside or behind a body reads as
/// hidden.</item>
/// <item><b>Extra</b>: a profile being edited (the Skeleton Collider Editor's working colliders), tested on its rig.</item>
/// </list>
/// </summary>
public static class OverlayOcclusion
{
    /// <summary>Scene geometry plus character bone colliders (minus <paramref name="ignoreRig"/>), plus an optional extra test.</summary>
    public static OverlayOcclusionTest Scene(Core core, DamageSystem? damage, Entity ignoreRig = default, OverlayOcclusionTest? extra = null)
    {
        return (origin, dir, distance) =>
        {
            if (distance <= 0f) return false;
            if (core.WorldQuery != null && core.WorldQuery.RaycastWorld(origin.ToFloat(), dir, distance, out _)) return true;
            if (damage != null && damage.Raycast(origin, dir, distance, out _, ignoreRig)) return true;
            return extra != null && extra(origin, dir, distance);
        };
    }

    /// <summary>Ray against one rig's colliders as given by <paramref name="profile"/> (for profiles that are not saved yet).</summary>
    public static OverlayOcclusionTest Profile(RagdollProfilePrototype? profile, IReadOnlyDictionary<string, Entity> bones)
    {
        return (origin, dir, distance) =>
        {
            if (profile == null) return false;
            foreach (var def in profile.Bodies)
            {
                if (!bones.TryGetValue(def.Bone, out var bone) || !SkeletonHierarchy.IsAlive(bone)) continue;
                var pose = BoneColliderMath.GetWorldPose(bone.Get<TransformComponent>().WorldMatrix, def);
                if (BoneColliderMath.Raycast(def, pose, origin, dir, distance, out _)) return true;
            }
            return false;
        };
    }
}
