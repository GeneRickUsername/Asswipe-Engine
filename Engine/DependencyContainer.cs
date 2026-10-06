using System.Reflection;
using System.Runtime.CompilerServices;

namespace Asswipe.Engine;

[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public class DependencyAttribute : Attribute { }

public class DependencyContainer
{
    private readonly Dictionary<Type, object> _registeredTypes = new();

    // Register system instances (e.g., PlanetGenerationSystem)
    public void Register<T>(T instance) where T : class
    {
        _registeredTypes[typeof(T)] = instance;
    }

    // Inject references into target objects automatically
    public void InjectDependencies(object target)
    {
        var type = target.GetType();
        var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // Inject Fields marked with [Dependency]
        foreach (var field in type.GetFields(flags))
        {
            if (Attribute.IsDefined(field, typeof(DependencyAttribute)))
            {
                if (_registeredTypes.TryGetValue(field.FieldType, out var dependency))
                {
                    field.SetValue(target, dependency);
                }
                else
                {
                    throw new InvalidOperationException($"No dependency registered for type {field.FieldType.Name}");
                }
            }
        }

        // Inject Properties marked with [Dependency]
        foreach (var prop in type.GetProperties(flags))
        {
            if (prop.CanWrite && Attribute.IsDefined(prop, typeof(DependencyAttribute)))
            {
                if (_registeredTypes.TryGetValue(prop.PropertyType, out var dependency))
                {
                    prop.SetValue(target, dependency);
                }
            }
        }
    }
}