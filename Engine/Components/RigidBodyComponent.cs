using BepuPhysics;

namespace Asswipe.Engine.Components;

public struct RigidBodyComponent : IComponent
{
    public BodyHandle Handle;
    public bool IsCreated;
}