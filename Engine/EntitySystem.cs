using Asswipe.Engine.YAML;

namespace Asswipe.Engine;

public abstract class EntitySystem : EngineClass, IEntitySystem
{
    [Dependency] public PrototypeManager Proto = default!;

    public abstract void RegisterSystem(EngineApp engine, Core core, World world);
}
