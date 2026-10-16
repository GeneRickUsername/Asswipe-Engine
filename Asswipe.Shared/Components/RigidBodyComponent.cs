using BepuPhysics;

namespace Asswipe.Shared.Components;

public struct RigidBodyComponent : IComponent
{
    public BodyHandle Handle;
    public bool IsCreated;
}