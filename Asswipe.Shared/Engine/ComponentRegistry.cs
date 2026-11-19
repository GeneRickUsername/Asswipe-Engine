using System.Reflection;
using Asswipe.Shared.Engine;

namespace Asswipe.Shared.Engine;

public interface IComponentRegistry
{
    IReadOnlyDictionary<string, Type> ComponentTypes { get; }
    bool TryGetType(string shorthandName, out Type type);
    IEnumerable<Type> GetAllTypes();
}

public class ComponentRegistry : EngineClass, IComponentRegistry
{
    private readonly Dictionary<string, Type> _cachedComponentTypes = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, Type> ComponentTypes => _cachedComponentTypes;

    public ComponentRegistry(Assembly? targetAssembly = null)
    {
        Assembly assemblyToScan = targetAssembly ?? Assembly.GetExecutingAssembly();

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            string? assemblyName = assembly.GetName().Name;
            if (assemblyName != null && assemblyName.StartsWith("Asswipe", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    CacheTypesFromAssembly(assembly);
                }
                catch
                {
                    // Safely ignore dynamic or restricted system assemblies
                }
            }
        }
    }

    private void CacheTypesFromAssembly(Assembly assembly)
    {
        foreach (Type type in assembly.GetTypes())
        {
            // Arch supports both structs and classes implementing IComponent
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
                    LogError($"'{baseName}' does not follow the 'Component' suffix naming convention.");
                }
            }
        }
    }

    public bool TryGetType(string shorthandName, out Type type)
    {
        return _cachedComponentTypes.TryGetValue(shorthandName, out type!);
    }

    public IEnumerable<Type> GetAllTypes()
    {
        return _cachedComponentTypes.Values.Distinct();
    }
}