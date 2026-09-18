using Flecs.NET.Core;

namespace Asswipe.Engine;

public abstract class EntitySystem : EngineClass, IEntitySystem
{
    public abstract void RegisterSystem(World world);
}
