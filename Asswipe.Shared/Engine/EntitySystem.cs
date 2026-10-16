using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Engine;

public abstract class EntitySystem : EngineClass, IEntitySystem
{
    [Dependency] public PrototypeManager Proto = default!;

    public EngineApp Engine;
    public Core Core;
    public World World;

    public virtual void RegisterSystem() { }
}
