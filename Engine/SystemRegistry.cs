using System.Reflection;

namespace Asswipe.Engine;

public class SystemRegistry : EngineClass
{
    private readonly Dictionary<Type, object> _systems = new();

    public void AutoRegisterAllSystems(EngineApp engine, Core core, World world, Assembly? targetAssembly = null)
    {
        Assembly assembly = targetAssembly ?? Assembly.GetExecutingAssembly();

        var systemTypes = assembly.GetTypes()
            .Where(t => typeof(IEntitySystem).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract)
            .ToList();

        // Pass 1: Instantiate all systems and cache them for resolution
        foreach (Type type in systemTypes)
        {
            try
            {
                object instance = Activator.CreateInstance(type)!;
                _systems[type] = instance;
            }
            catch (Exception ex)
            {
                LogError($"Failed to instantiate system '{type.Name}': {ex.InnerException?.Message ?? ex.Message}");
            }
        }

        // Pass 2: Inject [Dependency] references into all instantiated systems
        InjectAllDependencies();

        // Pass 3: Call RegisterSystem on fully wired system instances
        foreach (var (type, instance) in _systems)
        {
            try
            {
                if (instance is IEntitySystem entitySystem)
                {
                    entitySystem.RegisterSystem(engine, core, world);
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
    /// Injects registered dependencies into any object marked with [Dependency]
    /// </summary>
    public void InjectDependencies(object target)
    {
        var type = target.GetType();
        var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // Inject Fields
        foreach (var field in type.GetFields(flags))
        {
            if (Attribute.IsDefined(field, typeof(DependencyAttribute)))
            {
                if (TryResolveDependency(field.FieldType, out var dependency))
                {
                    field.SetValue(target, dependency);
                }
                else
                {
                    throw new InvalidOperationException($"No dependency registered for type '{field.FieldType.Name}' requested by '{type.Name}'.");
                }
            }
        }

        // Inject Properties
        foreach (var prop in type.GetProperties(flags))
        {
            if (prop.CanWrite && Attribute.IsDefined(prop, typeof(DependencyAttribute)))
            {
                if (TryResolveDependency(prop.PropertyType, out var dependency))
                {
                    prop.SetValue(target, dependency);
                }
                else
                {
                    throw new InvalidOperationException($"No dependency registered for type '{prop.PropertyType.Name}' requested by '{type.Name}'.");
                }
            }
        }
    }

    private void InjectAllDependencies()
    {
        foreach (var systemInstance in _systems.Values)
        {
            InjectDependencies(systemInstance);
        }
    }

    private bool TryResolveDependency(Type dependencyType, out object? dependency)
    {
        // 1. Direct match (e.g. asking for PlanetGenerationSystem)
        if (_systems.TryGetValue(dependencyType, out dependency))
            return true;

        // 2. Assignable/Interface match (e.g. asking for IPlanetManager)
        foreach (var (registeredType, instance) in _systems)
        {
            if (dependencyType.IsAssignableFrom(registeredType))
            {
                dependency = instance;
                return true;
            }
        }

        dependency = null;
        return false;
    }

    /// <summary>
    /// Gets a registered system instance by type.
    /// </summary>
    public T GetSystem<T>() where T : class
    {
        if (_systems.TryGetValue(typeof(T), out var system))
            return (T)system;

        throw new KeyNotFoundException($"System of type '{typeof(T).Name}' is not registered.");
    }
}