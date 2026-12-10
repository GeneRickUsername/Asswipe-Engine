using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuPhysics;

namespace Asswipe.Shared.Physics;

public struct SimpleNarrowPhaseCallbacks : INarrowPhaseCallbacks
{
    /// <summary>Optional same-group filter (ragdoll self-collision). Null = everything collides.</summary>
    public BodyCollisionGroups? Groups;

    public SimpleNarrowPhaseCallbacks(BodyCollisionGroups? groups) { Groups = groups; }

    public void Initialize(Simulation simulation) { }

    public readonly bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin)
    {
        if (Groups != null && a.Mobility != CollidableMobility.Static && b.Mobility != CollidableMobility.Static
            && !Groups.Allows(a.BodyHandle, b.BodyHandle))
            return false;
        // Character proxies never touch the static world.
        if (Groups != null && (a.Mobility == CollidableMobility.Static) != (b.Mobility == CollidableMobility.Static)
            && Groups.IsProxy(a.Mobility == CollidableMobility.Static ? b.BodyHandle : a.BodyHandle))
            return false;
        return true;
    }

    public readonly bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => true;

    public readonly bool ConfigureContactManifold<TManifold>(
        int workerIndex,
        CollidablePair pair,
        ref TManifold manifold,
        out PairMaterialProperties pairMaterial) where TManifold : unmanaged, IContactManifold<TManifold>
    {
        pairMaterial.FrictionCoefficient = 1f;
        pairMaterial.MaximumRecoveryVelocity = 2f;
        pairMaterial.SpringSettings = new SpringSettings(30, 1);
        return true;
    }

    public readonly bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold)
    {
        return true;
    }

    public void Dispose() { }
}
