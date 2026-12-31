using System.Reflection;

namespace Asswipe.Engine;

public static class IoCManager
{
    private static readonly Dictionary<Type, object> _registeredTypes = new();
    /// <summary>Held around every use of the table: tests start engines on several threads.</summary>
    private static readonly Lock _gate = new();

    public static void RegisterInstance(object instance, Type type)
    {
        lock (_gate) _registeredTypes[type] = instance;
    }

    /// <summary>
    /// Registers a singleton dependency instance.
    /// </summary>
    public static void Register<T>(T instance) where T : class
    {
        lock (_gate) _registeredTypes[typeof(T)] = instance;
    }

    /// <summary>
    /// Retrieves a registered dependency instance by type.
    /// </summary>
    public static T Resolve<T>() where T : class
    {
        if (TryResolve<T>() is { } instance)
            return instance;

        throw new KeyNotFoundException($"[IoCManager] No dependency registered for type '{typeof(T).Name}'.");
    }

    /// <summary>
    /// Retrieves a registered dependency instance by type.
    /// </summary>
    public static T? TryResolve<T>() where T : class
    {
        lock (_gate) return _registeredTypes.TryGetValue(typeof(T), out var instance) ? (T)instance : null;
    }

    /// <summary>
    /// Injects all registered dependencies into all registered instances.
    /// </summary>
    public static void InjectAllRegistered()
    {
        foreach (var instance in Snapshot().Select(r => r.Value).Distinct())
        {
            InjectDependencies(instance);
        }
    }

    /// <summary>
    /// Injects [Dependency]-marked fields and properties into the target object.
    /// </summary>
    public static void InjectDependencies(object target)
    {
        // Reflection never returns a base class's private members, so walk each class in turn:
        // EntitySystem's private [Dependency] fields would otherwise stay null in every system.
        var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        for (var type = target.GetType(); type != null; type = type.BaseType)
        {
            // 1. Inject Fields
            foreach (var field in type.GetFields(flags))
            {
                if (Attribute.IsDefined(field, typeof(DependencyAttribute)))
                {
                    if (TryResolve(field.FieldType, out var dependency))
                    {
                        field.SetValue(target, dependency);
                    }
                    else
                    {
                        throw new InvalidOperationException($"[IoCManager] No dependency registered for field '{field.Name}' ({field.FieldType.Name}) requested by '{target.GetType().Name}'.");
                    }
                }
            }

            // 2. Inject Properties
            foreach (var prop in type.GetProperties(flags))
            {
                if (prop.CanWrite && Attribute.IsDefined(prop, typeof(DependencyAttribute)))
                {
                    if (TryResolve(prop.PropertyType, out var dependency))
                    {
                        prop.SetValue(target, dependency);
                    }
                    else
                    {
                        throw new InvalidOperationException($"[IoCManager] No dependency registered for property '{prop.Name}' ({prop.PropertyType.Name}) requested by '{target.GetType().Name}'.");
                    }
                }
            }
        }
    }

    private static KeyValuePair<Type, object>[] Snapshot()
    {
        lock (_gate) return _registeredTypes.ToArray();
    }

    private static bool TryResolve(Type dependencyType, out object? dependency)
    {
        using var held = _gate.EnterScope();

        // Direct match
        if (_registeredTypes.TryGetValue(dependencyType, out dependency))
            return true;

        // Interface or assignable match
        foreach (var (registeredType, instance) in _registeredTypes)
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
    /// Disposes every registered IDisposable once (instances registered under several types are disposed a single time),
    /// skipping <paramref name="keep"/>, and unregisters what it disposed. Lets the owner tear down GPU-backed
    /// singletons while the device is still alive and dispose the core objects itself afterwards.
    /// </summary>
    public static void DisposeAllExcept(params object[] keep)
    {
        var skip = new HashSet<object>(keep, ReferenceEqualityComparer.Instance);
        var disposed = new HashSet<object>(ReferenceEqualityComparer.Instance);

        foreach (var (type, instance) in Snapshot())
        {
            if (skip.Contains(instance)) continue;

            if (instance is IDisposable disposable && disposed.Add(instance))
                disposable.Dispose();

            lock (_gate) _registeredTypes.Remove(type);
        }
    }

    /// <summary>Forgets every registration without disposing anything.</summary>
    public static void Clear()
    {
        lock (_gate) _registeredTypes.Clear();
    }

    public static void DisposeAll()
    {
        foreach (var (_, instance) in Snapshot())
        {
            if (instance is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
        Clear();
    }

}

