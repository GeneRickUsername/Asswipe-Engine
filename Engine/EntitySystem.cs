using Asswipe.Engine.YAML;

namespace Asswipe.Engine;

public abstract class EntitySystem : EngineClass, IEntitySystem
{
    [Dependency] public PrototypeManager Proto = default!;

    public EngineApp Engine;
    public Core Core;
    public World World;

    public abstract void RegisterSystem();
}
