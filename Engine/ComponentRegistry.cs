using System.Reflection;

namespace Asswipe.Engine;

public interface IComponentRegistry
{
    IReadOnlyDictionary<string, Type> ComponentTypes { get; }
    bool TryGetType(string shorthandName, out Type type);
}

public class ComponentRegistry : IComponentRegistry
{
    private readonly Dictionary<string, Type> _cachedComponentTypes = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, Type> ComponentTypes => _cachedComponentTypes;

    public ComponentRegistry(Assembly? targetAssembly = null)
    {
        CacheTypesFromAssembly(targetAssembly ?? Assembly.GetExecutingAssembly());
    }

    private void CacheTypesFromAssembly(Assembly assembly)
    {
        foreach (Type type in assembly.GetTypes())
        {
            if (typeof(IComponent).IsAssignableFrom(type) && !type.IsInterface && !type.IsAbstract)
            {
                string baseName = type.Name;
                if (baseName.EndsWith("Component", StringComparison.Ordinal))
                {
                    string strippedName = baseName[..^"Component".Length];
                    _cachedComponentTypes[strippedName] = type;
                }
                else
                {
                    Console.Error.WriteLine($"[ComponentRegistry Warning] '{baseName}' does not follow the 'Component' suffix naming convention.");
                }
            }
        }
    }

    public bool TryGetType(string shorthandName, out Type type)
    {
        return _cachedComponentTypes.TryGetValue(shorthandName, out type!);
    }
}