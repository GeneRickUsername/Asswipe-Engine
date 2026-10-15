using System.Globalization;
using System.Numerics;
using System.Reflection;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Engine.YAML;

public class MapLoader : EngineClass
{
    private readonly World _world;
    private readonly PrototypeManager _prototypeManager;
    private readonly IDeserializer _deserializer;
    private readonly ISerializer _serializer;

    public MapLoader(World world, PrototypeManager prototypeManager)
    {
        _world = world;
        _prototypeManager = prototypeManager;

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

        _deserializer = builder.Build();

        _serializer = new SerializerBuilder().Build();
    }

    /// <summary>
    /// Spawns an SS14 map from raw YAML string data in strict file sequence order.
    /// </summary>

    public Dictionary<int, Entity> LoadMapFromYaml(string mapYamlContent)
    {
        var mapFile = _deserializer.Deserialize<MapFile>(mapYamlContent);
        var spawnedUidToEntityMap = new Dictionary<int, Entity>();

        if (mapFile?.Entities == null) return spawnedUidToEntityMap;

        // Iterate groups in sequential order
        foreach (var group in mapFile.Entities)
        {
            string protoName = group.Proto;

            foreach (var entry in group.Entities)
            {
                var componentOverrides = ParseComponentOverrides(entry.Components);

                Entity spawnedEntity;
                if (string.IsNullOrEmpty(protoName))
                {
                    // Root/System Map Entity (e.g. uid 1)
                    spawnedEntity = _world.Entity();
                }
                else
                {
                    // Spawn via registered Entity Prototype
                    spawnedEntity = _prototypeManager.SpawnFromPrototype(protoName, componentOverrides);
                }

                if (spawnedEntity != default)
                {
                    spawnedUidToEntityMap[entry.Uid] = spawnedEntity;
                }
            }
        }

        LogInfo($"Successfully spawned SS14 Map containing {spawnedUidToEntityMap.Count} entities.");
        return spawnedUidToEntityMap;
    }

    private Dictionary<Type, Dictionary<string, object>> ParseComponentOverrides(List<Dictionary<string, object>> rawComponents)
    {
        var overrides = new Dictionary<Type, Dictionary<string, object>>();
        var compOverride = new Dictionary<string, object>();
        foreach (var compDict in rawComponents)
        {
            if (!compDict.TryGetValue("type", out var typeObj) || typeObj is not string typeName)
                continue;

            compOverride.Clear();

            // 1. Resolve registered component type
            if (!_prototypeManager.ComponentRegistry.TryGetType(typeName, out Type compType))
            {
                LogWarning($"Unknown component type '{typeName}' during map load. Skipping.");
                continue;
            }

            object compInstance = Activator.CreateInstance(compType)!;
            var fieldMap = compType.GetFields(BindingFlags.Public | BindingFlags.Instance)
                                   .ToDictionary(f => f.Name.ToLowerInvariant(), f => f);

            // 2. Map all specified fields on this component
            foreach (var (rawKey, rawVal) in compDict)
            {
                if (rawKey == "type" || rawVal == null) continue;

                string keyLower = rawKey.ToLowerInvariant();

                if (!fieldMap.TryGetValue(keyLower, out var field))
                {
                    LogError($"Unknown field '{rawKey}' for component '{compType.Name}' in map entity. Skipping.");
                    continue;
                }

                compOverride[rawKey] = rawVal;
            }

            overrides[compType] = compOverride;
        }

        return overrides;
    }

    private object ConvertValue(object rawVal, Type targetType)
    {
        if (rawVal.GetType() == targetType || targetType.IsAssignableFrom(rawVal.GetType()))
            return rawVal;

        try
        {
            string yaml = _serializer.Serialize(rawVal);
            return _deserializer.Deserialize(yaml, targetType)!;
        }
        catch
        {
            return Convert.ChangeType(rawVal, targetType);
        }
    }
}