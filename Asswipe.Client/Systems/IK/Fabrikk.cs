using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.IK;

public sealed partial class FabrikChainEvaluationSystem : EntitySystem
{
    private readonly QueryDescription _chainEvalQueryDesc = new QueryDescription()
        .WithAll<FabrikChainSourceComponent, BoneComponent, TransformComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;

    public override void RegisterSystem()
    {
    }

    public override void Update(float deltaTime)
    {
        Core.World.Query(in _chainEvalQueryDesc, (Entity entity, ref FabrikChainSourceComponent source, ref BoneComponent _, ref TransformComponent _) =>
        {
            if (source.Chains == null || source.Chains.Count == 0)
                return;

            for (int i = 0; i < source.Chains.Count; i++)
            {
                var chain = source.Chains[i];
                chain.ResolvedEntities ??= new List<Entity>(Math.Max(2, chain.ChainLength + 1));

                if (!IsChainCacheValid(chain.ResolvedEntities, chain.ChainLength))
                {
                    RefreshChainFromEffector(chain.ResolvedEntities, chain.ChainLength);
                }

                source.Chains[i] = chain;
            }
        });
    }

    private static bool IsChainCacheValid(List<Entity> resolved, int expectedChainLength)
    {
        if (resolved.Count < 2)
            return false;

        if (expectedChainLength > 0 && resolved.Count > expectedChainLength + 1)
            return false;

        for (int i = 0; i < resolved.Count; i++)
        {
            Entity e = resolved[i];
            if (e == Entity.Null || !e.IsAlive() || !e.Has<TransformComponent>())
                return false;
        }

        return true;
    }

    private static void RefreshChainFromEffector(List<Entity> resolved, int chainLength)
    {
        Entity effector = Entity.Null;
        for (int i = resolved.Count - 1; i >= 0; i--)
        {
            if (resolved[i] != Entity.Null && resolved[i].IsAlive() && resolved[i].Has<TransformComponent>())
            {
                effector = resolved[i];
                break;
            }
        }

        resolved.Clear();
        if (effector == Entity.Null || chainLength <= 0)
            return;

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
    }
}