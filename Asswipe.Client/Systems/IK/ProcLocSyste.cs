using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;
using Silk.NET.Maths;

namespace Asswipe.Client.Systems.IK;

public sealed partial class ProceduralLocomotionSystem : EntitySystem
{
    private readonly QueryDescription _locoQueryDesc = new QueryDescription()
        .WithAll<TransformComponent, SkeletonComponent, ProceduralLocomotionComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem() { }

    public override void Update(float deltaTime)
    {
        if (!float.IsNormal(deltaTime) || deltaTime <= 0f)
            return;

        float dt = MathF.Min(deltaTime, 0.1f);
        var invalidRigs = new List<Entity>();

        Core.World.Query(in _locoQueryDesc, (Entity rootEntity, ref TransformComponent rootTransform, ref SkeletonComponent skeleton, ref ProceduralLocomotionComponent loco) =>
        {
            if (loco.Limbs == null || loco.Limbs.Count == 0)
                return;

            bool isMoving = loco.MoveSpeed > 0.01f;
            float speedRate = isMoving ? loco.CycleSpeed * MathF.Max(0.25f, loco.MoveSpeed) : 0f;
            loco.CurrentPhase = (loco.CurrentPhase + dt * speedRate) % 1f;
            if (loco.CurrentPhase < 0f)
                loco.CurrentPhase += 1f;

            Vector3 moveDir = loco.MoveDirection.LengthSquared() > 1e-6f
                ? Vector3.Normalize(new Vector3(loco.MoveDirection.X, 0f, loco.MoveDirection.Z))
                : Vector3.UnitZ;
            if (moveDir.LengthSquared() < 1e-6f)
                moveDir = Vector3.UnitZ;

            Vector3 rightDir = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, moveDir));
            Vector3 rootPos = rootTransform.WorldMatrix.GetTranslation().ToFloat();
            Quaternion<double> rootRotD = rootTransform.Rotation.ToDouble();
            Quaternion rootRot = new Quaternion((float)rootRotD.X, (float)rootRotD.Y, (float)rootRotD.Z, (float)rootRotD.W);

            if (!float.IsFinite(rootPos.X) || !float.IsFinite(rootPos.Y) || !float.IsFinite(rootPos.Z))
                return;

            Dictionary<string, Entity>? boneLookup = null;
            if (skeleton.BoneEntities != null && skeleton.BoneEntities.Length > 0)
            {
                boneLookup = new Dictionary<string, Entity>(skeleton.BoneEntities.Length, StringComparer.Ordinal);
                foreach (var bone in skeleton.BoneEntities)
                {
                    if (!bone.IsAlive() || !bone.Has<BoneComponent>())
                        continue;

                    string name = bone.Get<BoneComponent>().BoneName;
                    if (!string.IsNullOrEmpty(name))
                        boneLookup[name] = bone;
                }
            }

            if (!Core.World.Has<FabrikChainSourceComponent>(rootEntity))
            {
                Core.World.Add(rootEntity, new FabrikChainSourceComponent
                {
                    Chains = new List<FabrikChainSpec>(loco.Limbs.Count)
                });
            }

            ref var chainSource = ref Core.World.Get<FabrikChainSourceComponent>(rootEntity);
            chainSource.Chains ??= new List<FabrikChainSpec>(loco.Limbs.Count);

            foreach (var limb in loco.Limbs)
            {
                if (string.IsNullOrWhiteSpace(limb.EndEffectorBone))
                    continue;

                if (boneLookup == null || !boneLookup.TryGetValue(limb.EndEffectorBone, out Entity effector) || !effector.IsAlive())
                {
                    LogError($"[ProceduralLocomotionSystem] Missing bone '{limb.EndEffectorBone}' on entity #{rootEntity.Id}; removing ProceduralLocomotionComponent.");
                    invalidRigs.Add(rootEntity);
                    return;
                }

                int chainIndex = FindOrCreateChainIndex(ref chainSource, effector, limb.EndEffectorBone, chainLength: 3);
                if (chainIndex < 0)
                {
                    LogError($"[ProceduralLocomotionSystem] Could not create FABRIK chain for '{limb.EndEffectorBone}' on entity #{rootEntity.Id}; removing ProceduralLocomotionComponent.");
                    invalidRigs.Add(rootEntity);
                    return;
                }

                float phase = (loco.CurrentPhase + limb.PhaseOffset) % 1f;
                Vector3 targetWorldPos = EvaluateStridePoint(rootPos, moveDir, rightDir, rootRot, limb, phase, isMoving);

                if (float.IsFinite(targetWorldPos.X) && float.IsFinite(targetWorldPos.Y) && float.IsFinite(targetWorldPos.Z))
                {
                    var spec = chainSource.Chains[chainIndex];
                    spec.TargetPosition = targetWorldPos.ToDouble();
                    chainSource.Chains[chainIndex] = spec;
                }
            }
        });

        for (int i = 0; i < invalidRigs.Count; i++)
        {
            Entity rig = invalidRigs[i];
            if (rig.IsAlive() && Core.World.Has<ProceduralLocomotionComponent>(rig))
            {
                Core.World.Remove<ProceduralLocomotionComponent>(rig);
            }
        }
    }

    private static int FindOrCreateChainIndex(ref FabrikChainSourceComponent source, Entity effector, string boneName, int chainLength)
    {
        for (int i = 0; i < source.Chains.Count; i++)
        {
            if (string.Equals(source.Chains[i].EndEffectorBone, boneName, StringComparison.Ordinal))
                return i;
        }

        if (!effector.Has<TransformComponent>())
            return -1;

        var resolved = new List<Entity>(chainLength + 1);
        Entity current = effector;
        for (int i = 0; i <= chainLength; i++)
        {
            if (current == Entity.Null || !current.IsAlive() || !current.Has<TransformComponent>())
                break;

            resolved.Add(current);

            if (!current.Has<ParentComponent>())
                break;

            Entity parent = current.Get<ParentComponent>().Parent;
            if (parent == Entity.Null || parent == current || resolved.Contains(parent))
                break;

            current = parent;
        }

        resolved.Reverse();
        if (resolved.Count < 2)
            return -1;

        var effectorTransform = effector.Get<TransformComponent>();
        var newSpec = new FabrikChainSpec
        {
            EndEffectorBone = boneName,
            Iterations = 10,
            Tolerance = 0.001f,
            TargetPosition = effectorTransform.Position,
            TargetRotation = effectorTransform.Rotation,
            HasTargetRotation = false,
            ResolvedEntities = resolved
        };

        source.Chains.Add(newSpec);
        return source.Chains.Count - 1;
    }

    private static Vector3 EvaluateStridePoint(
        Vector3 rootPos,
        Vector3 forwardDir,
        Vector3 rightDir,
        Quaternion rootRot,
        in ProceduralGaitLimbData limb,
        float phase,
        bool isMoving)
    {
        Vector3 baseOffset = Vector3.Transform(limb.RestLocalOffset, rootRot) + rightDir * limb.LateralOffset;

        if (!isMoving)
            return rootPos + baseOffset;

        // [0.0 .. 0.5] = stance phase (foot slides back along ground)
        // [0.5 .. 1.0] = swing phase (foot lifts in an arc and steps forward)
        float stridePos;
        float lift = 0f;

        if (phase < 0.5f)
        {
            float t = phase / 0.5f; // 0 -> 1
            stridePos = float.Lerp(limb.StrideLength * 0.5f, -limb.StrideLength * 0.5f, t);
        }
        else
        {
            float t = (phase - 0.5f) / 0.5f; // 0 -> 1
            stridePos = float.Lerp(-limb.StrideLength * 0.5f, limb.StrideLength * 0.5f, t);
            lift = MathF.Sin(t * MathF.PI) * limb.StrideHeight;
        }

        return rootPos + baseOffset + forwardDir * stridePos + Vector3.UnitY * lift;
    }
}