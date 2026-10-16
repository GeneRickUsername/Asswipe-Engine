using System.Reflection;

namespace Asswipe.Shared.Engine;

public class SystemRegistry : EngineClass
{
    private readonly Dictionary<Type, object> _systems = new();

    public void AutoRegisterAllSystems(EngineApp engine, Core core, World world, Assembly? targetAssembly = null)
    {
        Assembly assembly = targetAssembly ?? Assembly.GetExecutingAssembly();

        var systemTypes = assembly.GetTypes()
            .Where(t => typeof(IEntitySystem).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract)
            .ToList();

        // =========================================================================
        // PASS 1: Instantiate all systems with injection suppressed
        // =========================================================================
        InjectionContext.SuppressAutoInject = true;
        try
        {
            foreach (Type type in systemTypes)
            {
                try
                {
                    object instance = Activator.CreateInstance(type)!;
                    _systems[type] = instance;

                    if (instance is EntitySystem entitySystem)
                    {
                        entitySystem.Engine = engine;
                        entitySystem.Core = core;
                        entitySystem.World = world;
                    }

                    // Explicitly register systems in IoCManager so systems can inject each other
                    IoCManager.RegisterInstance(instance, type);
                }
                catch (Exception ex)
                {
                    LogError($"Failed to instantiate system '{type.Name}': {ex.InnerException?.Message ?? ex.Message}");
                }
            }
        }
        finally
        {
            InjectionContext.SuppressAutoInject = false;
        }

        // =========================================================================
        // PASS 2: Inject [Dependency] references into all instantiated systems
        // =========================================================================
        foreach (var instance in _systems.Values)
        {
            try
            {
                IoCManager.InjectDependencies(instance);
            }
            catch (Exception ex)
            {
                LogError($"Failed to inject dependencies for system '{instance.GetType().Name}': {ex.Message}");
            }
        }

        // =========================================================================
        // PASS 3: Call RegisterSystem on fully wired system instances
        // =========================================================================
        foreach (var (type, instance) in _systems)
        {
            try
            {
                if (instance is IEntitySystem entitySystem)
                {
                    entitySystem.RegisterSystem();
                    LogInfo($"Successfully auto-registered system: '{type.Name}'");
                }
            }
            catch (Exception ex)
            {
                LogError($"Failed to register system '{type.Name}': {ex.InnerException?.Message ?? ex.Message}");
            }
        }
    }

    /// <summary>
    /// Gets a registered system instance by type.
    /// </summary>
    public T GetSystem<T>() where T : class
    {
        if (_systems.TryGetValue(typeof(T), out var system))
            return (T)system;

        // Fallback to global IoC resolution if not in local registry
        return IoCManager.Resolve<T>();
    }
}