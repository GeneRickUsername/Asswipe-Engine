using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Shared.YAML;

public sealed partial class PrototypeManager : EngineClass
{
    public readonly IComponentRegistry ComponentRegistry;
    private readonly World _world;
    private readonly Dictionary<string, Entity> _prototypes = new();
    public readonly Dictionary<Type, Dictionary<string, IPrototype>> _dataPrototypes = new();
    private readonly Dictionary<string, Type> _prototypeTypes = new();

    public PrototypeManager(World world, IComponentRegistry componentRegistry)
    {
        _world = world;
        ComponentRegistry = componentRegistry;
        RegisterPrototypeTypes();
    }

    /// <summary>
    /// Automatically finds all implementations of IPrototype of loaded assemblies.
    /// </summary>
    private void RegisterPrototypeTypes()
    {
        var types = AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(a =>
            {
                try { return a.GetTypes(); }
                catch { return Type.EmptyTypes; } // Catch dynamic/unloads safely
            })
            .Where(t => typeof(IPrototype).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract);

        foreach (var type in types)
        {
            string key = type.Name.EndsWith("Prototype")
                ? type.Name[..^9]
                : type.Name;

            _prototypeTypes[key] = type;
            _dataPrototypes[type] = new Dictionary<string, IPrototype>();
        }
    }

    public void LoadPrototypesFromDirectory(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            LogError($"Directory not found: '{directoryPath}'");
            return;
        }

        var deferredEntityBlueprints = new List<EntityPrototype>();

        // YamlDotNet instances
        var builder = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties();

        // Automatically discover and instantiate all custom IYamlTypeConverters in the assembly
        var converterTypes = typeof(PrototypeManager).Assembly.GetTypes()
            .Where(t => typeof(IYamlTypeConverter).IsAssignableFrom(t)
                     && !t.IsInterface
                     && !t.IsAbstract
                     && t.GetConstructor(Type.EmptyTypes) != null);

        foreach (var converterType in converterTypes)
        {
            var converter = (IYamlTypeConverter)Activator.CreateInstance(converterType)!;
            builder.WithTypeConverter(converter);
        }

        var deserializer = builder.Build();

        var serializer = new SerializerBuilder().Build();

        foreach (string filePath in Directory.EnumerateFiles(directoryPath, "*.*", SearchOption.AllDirectories)
                     .Where(f => f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) ||
                                 f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                string content = File.ReadAllText(filePath);
                var rawList = deserializer.Deserialize<List<Dictionary<string, object>>>(content);

                if (rawList == null) continue;

                foreach (var rawDoc in rawList)
                {
                    // Check for the mandatory 'type' node
                    if (!rawDoc.TryGetValue("type", out object? rawType) || rawType is not string typeName)
                    {
                        LogWarning($"Node missing string 'type' in '{filePath}'. Skipping.");
                        continue;
                    }

                    // 1. FLECS ENTITY BLUEPRINT ROUTE (Check this FIRST so entities aren't treated as flat data prototypes)
                    if (typeName.Equals("entity", StringComparison.OrdinalIgnoreCase))
                    {
                        var bp = ParseBlueprintFromYamlData(rawDoc);
                        if (bp != null)
                        {
                            deferredEntityBlueprints.Add(bp);
                        }
                    }
                    // 2. DATA PROTOTYPE ROUTE (e.g. "ShaderPrototype", "ChildPrototype")
                    else if (_prototypeTypes.TryGetValue(char.ToUpperInvariant(typeName[0]) + typeName.Substring(1), out Type? targetType))
                    {
                        string yamlText = serializer.Serialize(rawDoc);
                        if (deserializer.Deserialize(yamlText, targetType) is IPrototype dataProto)
                        {
                            _dataPrototypes[targetType][dataProto.ID] = dataProto;
                            LogInfo($"Registered Data Prototype [{targetType.Name}]: '{dataProto.ID}'");
                        }
                    }
                    else
                    {
                        LogWarning($"Unknown prototype type '{typeName}' in '{filePath}'.");
                    }
                }
            }
            catch (Exception ex)
            {
                LogError($"Failed to parse '{filePath}': {ex.Message}");
            }
        }

        // 3. BUILD FLECS PREFABS
        // Sort so base entity prefabs build before child prefabs
        foreach (var bp in deferredEntityBlueprints.OrderBy(b => string.IsNullOrEmpty(b.Parent) ? 0 : 1))
        {
            BuildFlecsPrefab(bp, deserializer, serializer);
        }
    }

    private EntityPrototype? ParseBlueprintFromYamlData(Dictionary<string, object> doc)
    {
        if (!doc.TryGetValue("type", out var typeObj) || typeObj?.ToString() != "entity") return null;
        if (!doc.TryGetValue("id", out var idObj) || idObj == null) return null;

        var bp = new EntityPrototype { ID = idObj.ToString()! };

        if (doc.TryGetValue("parent", out var parentObj) && parentObj != null)
            bp.Parent = parentObj.ToString();

        if (doc.TryGetValue("components", out var compListObj) && compListObj is List<object> comps)
        {
            foreach (var compData in comps)
            {
                if (compData is Dictionary<object, object> compDict)
                {
                    var cleanDict = compDict.ToDictionary(k => k.Key.ToString()!, v => v.Value);
                    if (cleanDict.TryGetValue("type", out var cType) && cType != null)
                    {
                        bp.Components[cType.ToString()!] = cleanDict;
                    }
                }
                else if (compData is string tagType)
                {
                    bp.Components[tagType] = new Dictionary<string, object>();
                }
            }
        }
        return bp;
    }

    /// <summary>
    /// Fetch a data prototype by type and ID.
    /// </summary>
    public T Index<T>(string id) where T : class, IPrototype
    {
        if (_dataPrototypes.TryGetValue(typeof(T), out var dict) &&
            dict.TryGetValue(id, out var proto))
        {
            return (T)proto;
        }

        throw new KeyNotFoundException($"Prototype [{typeof(T).Name}] with ID '{id}' was not found!");
    }

    /// <summary>
    /// Try fetching a data prototype safely without throwing exceptions.
    /// </summary>
    public bool TryIndex<T>(string id, out T? prototype) where T : class, IPrototype
    {
        prototype = null;
        if (_dataPrototypes.TryGetValue(typeof(T), out var dict) &&
            dict.TryGetValue(id, out var proto))
        {
            prototype = (T)proto;
            return true;
        }
        return false;
    }

    private object ConvertValue(object rawVal, Type targetType, IDeserializer deserializer, ISerializer serializer)
    {
        if (rawVal.GetType() == targetType || targetType.IsAssignableFrom(rawVal.GetType()))
            return rawVal;

        try
        {
            // Re-serialize raw YamlDotNet object to YAML string, then deserialize using configured converters
            string yaml = serializer.Serialize(rawVal);
            return deserializer.Deserialize(yaml, targetType)!;
        }
        catch
        {
            return Convert.ChangeType(rawVal, targetType);
        }
    }

    public Dictionary<int, Entity> SpawnMapFromFilePath(string mapFilePath)
    {
        if (!File.Exists(mapFilePath))
        {
            LogError($"Map file path not found: '{mapFilePath}'");
            return new Dictionary<int, Entity>();
        }

        string rawYaml = File.ReadAllText(mapFilePath);
        var mapLoader = new MapLoader(_world, this);
        return mapLoader.LoadMapFromYaml(rawYaml);
    }
}
