using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Engine;

namespace Asswipe.Systems.IK;

public sealed partial class IKInitializerSystem : EntitySystem
{
    // Arch: Declarative query to find entities awaiting IK setup
    private readonly QueryDescription _ikSetupQueryDesc = new QueryDescription()
        .WithAll<SkeletonComponent, IKSetupComponent>();

    // Route execution to your Initialization or PrePhysics phase
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem()
    {
        // Initialization if needed
    }

    public override void Update(float deltaTime)
    {
        // Process all entities with an IKSetupComponent (acting as a deferred initializer pass)
        Core.World.Query(in _ikSetupQueryDesc, (Entity rootEntity, ref SkeletonComponent skeleton, ref IKSetupComponent ikSetup) =>
        {
            ApplyIKDataToSkeleton(rootEntity, ref skeleton, ref ikSetup);

            // Remove the IKSetupComponent now that runtime setup is complete
            Core.World.Remove<IKSetupComponent>(rootEntity);
        });
    }

    private void ApplyIKDataToSkeleton(Entity rootEntity, ref SkeletonComponent skeleton, ref IKSetupComponent ikSetup)
    {
        // 1. Index all loaded bone entities
        var boneMap = new Dictionary<string, Entity>(skeleton.BoneEntities.Length);
        foreach (var boneEntity in skeleton.BoneEntities)
        {
            if (!boneEntity.IsAlive()) continue;

            // Note: If bone names are stored as a component in Arch (e.g. BoneNameComponent), retrieve it here.
            // string boneName = world.Get<BoneNameComponent>(boneEntity).Name;
            // Assuming your boneEntity wrapper or naming scheme is accessible:
            string boneName = boneEntity.ToString()!; // Replace with your naming component lookup if needed

            if (!string.IsNullOrEmpty(boneName))
            {
                boneMap[boneName] = boneEntity;
            }
        }

        // 2. Attach IKChainComponent to target End-Effector bones
        if (ikSetup.Chains != null)
        {
            foreach (var chainData in ikSetup.Chains)
            {
                if (!boneMap.TryGetValue(chainData.EndEffectorBone, out Entity effectorBone))
                {
                    LogError($"Could not find bone '{chainData.EndEffectorBone}' on root entity #{rootEntity.Id}");
                    continue;
                }

                // Resolve Target entity handle
                Entity targetEntity = string.IsNullOrEmpty(chainData.TargetEntityName)
                    ? SpawnEntity() // Fallback handle
                    : default; // Replace with your lookup strategy if targeting named entities

                var ikChain = new IKChainComponent
                {
                    TargetEntity = targetEntity,
                    ChainLength = chainData.ChainLength,
                    Iterations = 10,
                    Tolerance = 0.001f
                };

                if (effectorBone.Has<IKChainComponent>())
                    SetComponent(effectorBone, ikChain);
                else
                    AddComponent(effectorBone, ikChain);
            }
        }

        // 3. Attach IKJointConstraintComponent to specific joint bones
        if (ikSetup.Constraints != null)
        {
            foreach (var constraintData in ikSetup.Constraints)
            {
                if (!boneMap.TryGetValue(constraintData.BoneName, out Entity jointBone))
                {
                    LogError($"[IKSetup] Could not find constraint bone '{constraintData.BoneName}' on root entity #{rootEntity.Id}");
                    continue;
                }

                var constraintComp = new IKJointConstraintComponent
                {
                    Type = constraintData.Type,
                    HingeAxis = constraintData.HingeAxis,
                    MinAngleDegrees = constraintData.MinAngle,
                    MaxHingeAngleDegrees = constraintData.MaxAngle,
                    MaxAngleDegrees = constraintData.MaxAngle
                };

                if (jointBone.Has<IKJointConstraintComponent>())
                    SetComponent(jointBone, constraintComp);
                else
                    AddComponent(jointBone, constraintComp);
            }
        }
    }
}