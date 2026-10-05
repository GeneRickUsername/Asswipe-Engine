using Asswipe.Engine.Components;
using Asswipe.Engine.Components.Bones;

namespace Asswipe.Engine.Systems.IK;

public sealed class IKInitializerSystem : EntitySystem
{
    public override void RegisterSystem(EngineApp engine, Core core, World world)
    {
        // Triggers automatically whenever SkeletonComponent is added/updated 
        // on an entity that also has an IKSetupComponent
        world.Observer<SkeletonComponent, IKSetupComponent>("OnSkeletonLoadedForIK")
            .Event(Ecs.OnSet)
            .Each((Entity rootEntity, ref SkeletonComponent skeleton, ref IKSetupComponent ikSetup) =>
            {
                ApplyIKDataToSkeleton(world, rootEntity, skeleton, ikSetup);
            });
    }

    private void ApplyIKDataToSkeleton(World world, Entity rootEntity, in SkeletonComponent skeleton, in IKSetupComponent ikSetup)
    {
        // 1. Index all loaded bone entities by their node names
        var boneMap = new Dictionary<string, Entity>(skeleton.BoneEntities.Length);
        foreach (var boneEntity in skeleton.BoneEntities)
        {
            if (!boneEntity.IsAlive()) continue;

            string boneName = boneEntity.Name();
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
                    LogError($"Could not find bone '{chainData.EndEffectorBone}' on {rootEntity.Name()}");
                    continue;
                }

                // Resolve Target entity handle (e.g., look up by name or handle)
                Entity targetEntity = string.IsNullOrEmpty(chainData.TargetEntityName)
                    ? world.Entity() // Fallback handle or search entity
                    : world.Lookup(chainData.TargetEntityName);

                effectorBone.Set(new IKChainComponent
                {
                    TargetEntity = targetEntity,
                    ChainLength = chainData.ChainLength,
                    Iterations = 10,
                    Tolerance = 0.001f
                });
            }
        }

        // 3. Attach IKJointConstraintComponent to specific joint bones
        if (ikSetup.Constraints != null)
        {
            foreach (var constraintData in ikSetup.Constraints)
            {
                if (!boneMap.TryGetValue(constraintData.BoneName, out Entity jointBone))
                {
                    LogError($"[IKSetup] Could not find constraint bone '{constraintData.BoneName}' on {rootEntity.Name()}");
                    continue;
                }

                jointBone.Set(new IKJointConstraintComponent
                {
                    Type = constraintData.Type,
                    HingeAxis = constraintData.HingeAxis,
                    MinAngleDegrees = constraintData.MinAngle,
                    MaxHingeAngleDegrees = constraintData.MaxAngle,
                    MaxAngleDegrees = constraintData.MaxAngle
                });
            }
        }

        // 4. Remove IKSetupComponent now that runtime setup is complete
        rootEntity.Remove<IKSetupComponent>();
    }
}