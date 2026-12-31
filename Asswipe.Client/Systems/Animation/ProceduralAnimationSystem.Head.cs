using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Animation;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Extensions;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.Animation;

/// <summary>
/// Posed-world transform lookup helper used by foot surface alignment (chest/head look overrides removed so pure procedural
/// torso, spine, and head motion stays unobstructed).
/// </summary>
public sealed partial class ProceduralAnimationSystem
{
    private static bool PosedWorld(Entity bone, IReadOnlyDictionary<string, BonePoseSample> pose, out Vector3D<double> position, out Quaternion rotation)
    {
        position = Vector3D<double>.Zero;
        rotation = Quaternion.Identity;
        if (!SkeletonHierarchy.IsAlive(bone)) return false;

        var chain = new List<Entity>(16);
        Entity cur = bone;
        for (int i = 0; i <= SkeletonHierarchy.MaxDepth && SkeletonHierarchy.IsAlive(cur); i++)
        {
            chain.Add(cur);
            if (!SkeletonHierarchy.TryGetParent(cur, out Entity parent)) break;
            cur = parent;
        }

        Vector3D<double> worldPos = Vector3D<double>.Zero;
        Quaternion worldRot = Quaternion.Identity;
        Vector3 worldScale = Vector3.One;

        for (int i = chain.Count - 1; i >= 0; i--)
        {
            Entity e = chain[i];
            Vector3D<double> localPos = Vector3D<double>.Zero;
            Quaternion localRot = Quaternion.Identity;
            Vector3 localScale = Vector3.One;

            if (e.Has<BoneComponent>() && pose.TryGetValue(e.Get<BoneComponent>().BoneName ?? string.Empty, out var sample))
            {
                localPos = new Vector3D<double>(sample.Position.X, sample.Position.Y, sample.Position.Z);
                localRot = sample.Rotation.LengthSquared() > 1e-12f ? Quaternion.Normalize(sample.Rotation) : Quaternion.Identity;
                localScale = sample.Scale;
            }
            else if (e.Has<TransformComponent>())
            {
                var t = e.Get<TransformComponent>();
                localPos = t.Position;
                localRot = t.Rotation.LengthSquared() > 1e-12f ? Quaternion.Normalize(t.Rotation) : Quaternion.Identity;
                localScale = t.Scale;
            }

            Vector3 scaled = new((float)localPos.X * worldScale.X, (float)localPos.Y * worldScale.Y, (float)localPos.Z * worldScale.Z);
            worldPos += Vector3.Transform(scaled, worldRot).ToDouble();
            worldRot = Quaternion.Normalize(Quaternion.Concatenate(localRot, worldRot));
            worldScale *= localScale;
        }

        position = worldPos;
        rotation = worldRot;
        return double.IsFinite(position.X) && FabrikSolver.IsFinite(rotation);
    }
}
