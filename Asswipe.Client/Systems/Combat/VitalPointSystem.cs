using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using Asswipe.Shared.Prototypes.Combat;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Combat;

/// <summary>
/// Where the vital spots are: which spot a move is after, and where a named spot is on a body (world). The spots
/// themselves (bone, offset, which blows default to them) are <see cref="VitalSpotPrototype"/> data; strike targeting
/// (CombatActionSystem.Aim) and the defender's reading of a blow use this.
/// </summary>
public sealed class VitalPointSystem : EntitySystem
{
    /// <summary>How far along a limb bone (m) a blow aimed at the limb lands (a spot named after a bone, like <c>forearm.R</c>).</summary>
    public float LimbAimAlong = 0.12f;

    private readonly Dictionary<string, Entity> _aimBones = new(StringComparer.Ordinal);

    /// <summary>Fallback spots when no prototype names a default for the blow (they match VitalSpots.yml).</summary>
    private const string FallbackArm = "SolarPlexus", FallbackLeg = "Ribs";

    /// <summary>The vital spot a move is after (by name or by its height and limb).</summary>
    public string AimSpot(AttackDefinition atk)
    {
        if (!string.IsNullOrEmpty(atk.Aim)) return atk.Aim!;
        bool leg = CombatActionSystem.LegLimb(atk.Limb);
        foreach (var spot in Proto.EnumeratePrototypes<VitalSpotPrototype>())
            if (spot.DefaultHeight == atk.Height && spot.DefaultLeg == leg) return spot.ID;
        return leg ? FallbackLeg : FallbackArm;
    }

    /// <summary>
    /// Where a named vital spot is on <paramref name="target"/> (world), for a blow from <paramref name="atk"/>'s limb (a
    /// hook from the right hand finds the left temple, a right round kick the left thigh). False if the rig lacks the bone.
    /// </summary>
    public bool TryVitalPoint(Entity target, string spot, AttackDefinition atk, out Vector3D<double> point)
    {
        point = default;
        if (!SkeletonHierarchy.IsAlive(target) || !target.Has<TransformComponent>()) return false;
        _aimBones.Clear();
        SkeletonHierarchy.BuildBoneNameMap(target, _aimBones);
        // The side of the target the limb comes round to: the attacker's right meets the target's left (+X, its left).
        float side = CombatActionSystem.LeftLimb(atk.Limb) ? -1f : 1f;
        string sideTag = side > 0f ? ".L" : ".R";
        var vital = Proto.TryIndex<VitalSpotPrototype>(spot);
        // A bone by name (a counter at the arm that threw the blow): halfway along it.
        if (vital == null && spot.Contains('.') && _aimBones.TryGetValue(spot, out var limbBone) && SkeletonHierarchy.IsAlive(limbBone))
        {
            var world = SkeletonHierarchy.ComputeWorldMatrix(limbBone);
            var boneRot = BoneColliderMath.ExtractRotation(world);
            point = world.GetTranslation() + Vector3.Transform(new Vector3(0f, LimbAimAlong, 0f), boneRot).ToDouble();
            return double.IsFinite(point.X + point.Y + point.Z);
        }
        if (vital == null || string.IsNullOrEmpty(vital.Bone)) return false;
        if (!_aimBones.TryGetValue(vital.Bone.Replace("{side}", sideTag), out var bone) || !SkeletonHierarchy.IsAlive(bone)) return false;
        var rot = target.Get<TransformComponent>().Rotation;
        var origin = SkeletonHierarchy.ComputeWorldMatrix(bone).GetTranslation();
        if (!string.IsNullOrEmpty(vital.MidpointBone) && _aimBones.TryGetValue(vital.MidpointBone.Replace("{side}", sideTag), out var other) && SkeletonHierarchy.IsAlive(other))
            origin = (origin + SkeletonHierarchy.ComputeWorldMatrix(other).GetTranslation()) * 0.5; // e.g. halfway down the thigh
        Vector3 local = vital.MirrorX ? new Vector3(vital.Local.X * side, vital.Local.Y, vital.Local.Z) : vital.Local;
        point = origin + Vector3.Transform(local, rot).ToDouble();
        return double.IsFinite(point.X + point.Y + point.Z);
    }
}
