using System.Reflection;
using System.Runtime.InteropServices;
using Asswipe.Engine;

namespace Asswipe.Shared.Engine;

public interface IComponentRegistry
{
    IReadOnlyDictionary<string, Type> ComponentTypes { get; }
    bool TryGetType(string shorthandName, out Type type);
    void RegisterAllWithFlecs(World world);
}

public class ComponentRegistry : EngineClass, IComponentRegistry
{
    private readonly Dictionary<string, Type> _cachedComponentTypes = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, Type> ComponentTypes => _cachedComponentTypes;

    public ComponentRegistry(Assembly? targetAssembly = null)
    {
        if (targetAssembly != null)
        {
            CacheTypesFromAssembly(targetAssembly);
        }
        else
        {
            // Scan all loaded assemblies in the AppDomain belonging to your project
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
                        // Ignore dynamic or restricted system assemblies safely
                    }
                }
            }
        }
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
                    LogError($"'{baseName}' does not follow the 'Component' suffix naming convention.");
                }
            }
        }
    }

    public bool TryGetType(string shorthandName, out Type type)
    {
        return _cachedComponentTypes.TryGetValue(shorthandName, out type!);
    }

    public void RegisterAllWithFlecs(World world)
    {
        foreach (Type type in _cachedComponentTypes.Values)
        {
            // 1. Get UntypedComponent handle directly using C# System.Type
            UntypedComponent component = GetComponentHandle(world, type);

            // Skip reflection for tag components (empty structs)
            FieldInfo[] fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance);
            if (fields.Length == 0) continue;

            bool isSequentialOrExplicit = type.IsValueType &&
                                         (type.IsLayoutSequential || type.IsExplicitLayout);

            foreach (FieldInfo field in fields)
            {
                // Skip managed generic collections (e.g., List<T>) that cannot map to standard C memory layout
                if (field.FieldType.IsGenericType && field.FieldType.GetGenericTypeDefinition() == typeof(List<>))
                {
                    continue;
                }

                // 2. Register field type with Flecs to obtain its Type Entity ID
                UntypedComponent fieldTypeComponent = GetComponentHandle(world, field.FieldType);
                ulong fieldTypeId = fieldTypeComponent.Id;

                // 3. Compute field byte offset in struct layout
                int offset = 0;
                if (isSequentialOrExplicit)
                {
                    try
                    {
                        offset = (int)Marshal.OffsetOf(type, field.Name);
                    }
                    catch (ArgumentException)
                    {
                        offset = 0;
                    }
                }

                // 4. Register member layout with Flecs (FieldType ID, Name, Count, Offset)
                component.Member(fieldTypeId, field.Name, count: 0, offset: offset);
            }
        }
    }

    private static readonly MethodInfo GenericComponentMethod = typeof(World)
        .GetMethods(BindingFlags.Public | BindingFlags.Instance)
        .First(m => m.Name == nameof(World.Component)
                 && m.IsGenericMethod
                 && m.GetParameters().Length == 0);

    /// <summary>
    /// Helper to dynamically execute world.Component<T>() using a System.Type instance.
    /// </summary>
    private UntypedComponent GetComponentHandle(World world, Type componentType)
    {
        // 1. Get the generic World.Component<T>() method
        MethodInfo genericMethod = GenericComponentMethod.MakeGenericMethod(componentType);

        // 2. Invoke world.Component<T>() -> returns Component<T> boxed as object
        object componentObj = genericMethod.Invoke(world, null)!;

        // 3. Extract the underlying Entity handle using property reflection
        // All Component<T> structs expose an 'Entity' property or implicit conversion to Entity/ulong ID
        PropertyInfo entityProperty = componentObj.GetType().GetProperty("Entity")
            ?? throw new InvalidOperationException($"Could not find 'Entity' property on {componentObj.GetType().Name}");

        Entity entity = (Entity)entityProperty.GetValue(componentObj)!;

        // 4. Construct UntypedComponent from the Entity ID
        return world.Component(entity.Id);
    }

    private static int GetManagedFieldOffset(FieldInfo field)
    {
        // For structs with managed reference types where Marshal.OffsetOf fails,
        // calculate relative layout order based on field metadata tokens or explicit attributes.
        var offsetAttr = field.GetCustomAttribute<FieldOffsetAttribute>();
        if (offsetAttr != null)
            return offsetAttr.Value;

        // Default fallback to 0 for dynamically layout-managed objects
        return 0;
    }
}
