using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.IK;
public sealed partial class FabrikChainInitSystem : EntitySystem
{
    private readonly QueryDescription _initQueryDesc = new QueryDescription()
        .WithAll<SkeletonComponent, TransformComponent, FabrikChainInitComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem()
    {
    }

    public override void Update(float deltaTime)
    {
        Core.World.Query(in _initQueryDesc, (Entity rigEntity, ref SkeletonComponent skeleton, ref TransformComponent _, ref FabrikChainInitComponent initComp) =>
        {
            bool success = InitializeChains(rigEntity, in skeleton, initComp.Entries);
            if (!success)
            {
                LogError($"[FabrikChainInitSystem] Failed to initialize IK chains on entity #{rigEntity.Id}.");
            }

            RemoveComponent<FabrikChainInitComponent>(rigEntity);
        });
    }

    private bool InitializeChains(Entity rigEntity, in SkeletonComponent skeleton, List<FabrikChainInitEntry>? entries)
    {
        if (entries == null || entries.Count == 0)
            return true;

        if (skeleton.BoneEntities == null || skeleton.BoneEntities.Length == 0)
        {
            LogError($"[FabrikChainInitSystem] Entity #{rigEntity.Id} has no BoneEntities on SkeletonComponent.");
            return false;
        }

        var boneLookup = new Dictionary<string, Entity>(skeleton.BoneEntities.Length, StringComparer.Ordinal);
        foreach (var boneEntity in skeleton.BoneEntities)
        {
            if (!boneEntity.IsAlive() || !boneEntity.Has<BoneComponent>())
                continue;

            string boneName = boneEntity.Get<BoneComponent>().BoneName;
            if (!string.IsNullOrEmpty(boneName))
            {
                boneLookup[boneName] = boneEntity;
            }
        }

        if (!rigEntity.Has<FabrikChainSourceComponent>())
        {
            AddComponent(rigEntity, new FabrikChainSourceComponent
            {
                Chains = new List<FabrikChainSpec>(entries.Count)
            });
        }

        ref var sourceComp = ref Core.World.Get<FabrikChainSourceComponent>(rigEntity);
        sourceComp.Chains ??= new List<FabrikChainSpec>(entries.Count);

        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.SourceName))
            {
                LogError($"[FabrikChainInitSystem] Missing SourceName on entity #{rigEntity.Id}.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(entry.ChainSpec.EndEffectorBone))
            {
                LogError($"[FabrikChainInitSystem] Missing EndEffectorBone on entity #{rigEntity.Id}.");
                return false;
            }

            if (!boneLookup.TryGetValue(entry.SourceName, out Entity sourceBone) || !sourceBone.IsAlive() || !sourceBone.Has<TransformComponent>())
            {
                LogError($"[FabrikChainInitSystem] Could not find source bone '{entry.SourceName}' on entity #{rigEntity.Id}.");
                return false;
            }

            if (!boneLookup.TryGetValue(entry.ChainSpec.EndEffectorBone, out Entity effectorBone) || !effectorBone.IsAlive() || !effectorBone.Has<TransformComponent>())
            {
                LogError($"[FabrikChainInitSystem] Could not find effector bone '{entry.ChainSpec.EndEffectorBone}' on entity #{rigEntity.Id}.");
                return false;
            }

            var spec = entry.ChainSpec;
            spec.ResolvedEntities ??= new List<Entity>(Math.Max(2, spec.ChainLength + 1));
            BuildChainBetween(sourceBone, effectorBone, spec.ChainLength, spec.ResolvedEntities);

            if (spec.ResolvedEntities.Count < 2)
            {
                LogError($"[FabrikChainInitSystem] Invalid chain between '{entry.SourceName}' and '{spec.EndEffectorBone}' on entity #{rigEntity.Id}.");
                return false;
            }

            sourceComp.Chains.Add(spec);
        }

        return true;
    }

    private static void BuildChainBetween(Entity sourceBone, Entity endEffector, int maxLength, List<Entity> output)
    {
        output.Clear();
        Entity current = endEffector;
        int steps = maxLength > 0 ? maxLength : 16;

        for (int i = 0; i <= steps; i++)
        {
            if (current == Entity.Null || !current.IsAlive() || !current.Has<TransformComponent>())
                break;

            output.Add(current);

            if (current == sourceBone)
                break;

            if (!current.Has<ParentComponent>())
                break;

            Entity parent = current.Get<ParentComponent>().Parent;
            if (parent == Entity.Null || parent == current || output.Contains(parent))
                break;

            current = parent;
        }

        if (output.Count == 0 || output[^1] != sourceBone)
        {
            output.Clear();
            return;
        }

        output.Reverse(); // Root/Source (0) -> End-Effector (N-1)
    }
}