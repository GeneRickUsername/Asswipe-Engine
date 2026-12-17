using Asswipe.Shared.Prototypes.Physics;
using Asswipe.Shared.YAML;
using BepuPhysics;

namespace Asswipe.Shared.Components.Physics;

/// <summary>
/// Gives an entity its collision shapes from a <see cref="ColliderSetPrototype"/>. With a <see cref="RigidBodyComponent"/> of
/// shape <see cref="RigidBodyShapeKind.Compound"/> the shapes become one compound body; on its own (no rigid body) they become
/// one static compound collider, which is how static meshes get collision.
/// </summary>
public struct ColliderSetComponent : IComponent
{
    public ProtoId<ColliderSetPrototype> Set;

    // Runtime state of the static collider (not authored).
    public StaticHandle StaticHandle;
    public bool StaticCreated;
}
