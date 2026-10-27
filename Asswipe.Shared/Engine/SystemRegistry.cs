using System.Reflection;
using LiteNetLib;

namespace Asswipe.Shared.Engine;

public class SystemRegistry : EngineClass
{
    private readonly Dictionary<Type, object> _systems = new();

    public void AutoRegisterAllSystems(Core core, World world)
    {
        // If a specific assembly is passed, use it. Otherwise, gather types from ALL loaded assemblies in the AppDomain.
        var systemTypes = new List<Type>();

        // Loop through all assemblies currently loaded into the AppDomain
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                var types = assembly.GetTypes()
                    .Where(t => typeof(IEntitySystem).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract);

                systemTypes.AddRange(types);
            }
            catch (ReflectionTypeLoadException ex)
            {
                // Some assemblies might throw if certain dependencies are missing; load what we can safely find
                var types = ex.Types.Where(t => t != null && typeof(IEntitySystem).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract)!;
                systemTypes.AddRange(types!);
            }
            catch (Exception)
            {
                // Ignore system/dynamic assemblies that refuse reflection
            }
        }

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
                        entitySystem.Core = core;
                        entitySystem.World = world;
                    }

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
                    entitySystem.Register();
                    LogInfo($"Successfully auto-registered system: '{type.Name}'");
                }
            }
            catch (Exception ex)
            {
                LogError($"Failed to register system '{type.Name}': {ex.InnerException?.Message ?? ex.Message}");
            }
        }
    }

    public EntitySystem? TryGetSystem(Type t)
    {
        if (_systems.TryGetValue(t, out var system))
            return (EntitySystem)system;

        return null;
    }

    public T GetSystem<T>() where T : class
    {
        if (_systems.TryGetValue(typeof(T), out var system))
            return (T)system;

        return IoCManager.Resolve<T>();
    }
}