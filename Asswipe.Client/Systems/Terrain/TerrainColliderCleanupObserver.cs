using Arch.Core.Extensions;
using Asswipe.Client.Components.Planet;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Physics;
using BepuPhysics.Collidables;

namespace Asswipe.Systems.Terrain;

public sealed partial class TerrainColliderCleanupObserver : EntitySystem
{
    [Dependency] private PhysicsContext _physics = default!;

    public override void RegisterSystem() { }

    // TerrainPhysicsSystem.OnRemoveComponent owns collider teardown (static, shape, triangle buffer). This observer used
    // to free the same static and shape as well, depending on handler order: the second Shapes.Remove released a shape
    // slot twice, so later shapes (ragdoll bodies, editor floors) could share an index with a terrain mesh and objects
    // fell through the ground. It is kept as an extension point only.
    [Event]
    public void OnTerrainColliderRemoved(ref ComponentRemovedEvent ev) { }

    public override void Update(float deltaTime) { }
}