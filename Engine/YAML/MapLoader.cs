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

                // Special case handling for SS14 short-hand Transform fields if necessary
                if (typeName.Equals("Transform", StringComparison.OrdinalIgnoreCase))
                {
                    if (keyLower == "pos" && rawVal is string posStr)
                    {
                        string[] coords = posStr.Split(',');
                        if (coords.Length == 3 &&
                            float.TryParse(coords[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                            float.TryParse(coords[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) &&
                            float.TryParse(coords[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                        {
                            if (fieldMap.TryGetValue("position", out var posField) || fieldMap.TryGetValue("pos", out posField))
                            {
                                posField.SetValue(compInstance, new Vector3(x, y, z));
                            }
                        }
                        continue;
                    }

                    if (keyLower == "rot" && rawVal is string rotStr)
                    {
                        if (float.TryParse(rotStr.Replace(" rad", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float rotRad))
                        {
                            if (fieldMap.TryGetValue("rotation", out var rotField) || fieldMap.TryGetValue("rot", out rotField))
                            {
                                rotField.SetValue(compInstance, rotRad);
                            }
                        }
                        continue;
                    }
                }

                if (!fieldMap.TryGetValue(keyLower, out var field))
                {
                    LogWarning($"Unknown field '{rawKey}' for component '{compType.Name}' in map entity. Skipping.");
                    continue;
                }

                try
                {
                    bool isListType = typeof(System.Collections.IList).IsAssignableFrom(field.FieldType);

                    if (rawVal is List<object> arrayData)
                    {
                        if (isListType)
                        {
                            // Handle Lists (e.g., List<string>, List<CustomData>)
                            Type elementType = field.FieldType.IsGenericType
                                ? field.FieldType.GetGenericArguments()[0]
                                : typeof(object);

                            var listInstance = (System.Collections.IList)Activator.CreateInstance(field.FieldType)!;

                            foreach (var elementRaw in arrayData)
                            {
                                if (elementRaw is Dictionary<object, object> elemDict)
                                {
                                    object elemInstance = Activator.CreateInstance(elementType)!;
                                    var elemFieldMap = elementType.GetFields(BindingFlags.Public | BindingFlags.Instance)
                                        .ToDictionary(f => f.Name.ToLowerInvariant(), f => f);

                                    foreach (var (k, v) in elemDict)
                                    {
                                        string kLower = k.ToString()!.ToLowerInvariant();
                                        if (elemFieldMap.TryGetValue(kLower, out var elemField) && v != null)
                                        {
                                            object convertedElemVal = ConvertValue(v, elemField.FieldType);
                                            elemField.SetValue(elemInstance, convertedElemVal);
                                        }
                                    }
                                    listInstance.Add(elemInstance);
                                }
                                else
                                {
                                    object convertedElemVal = ConvertValue(elementRaw, elementType);
                                    listInstance.Add(convertedElemVal);
                                }
                            }

                            field.SetValue(compInstance, listInstance);
                        }
                        else if (!field.FieldType.IsPrimitive && field.FieldType != typeof(string))
                        {
                            // Handle custom structs / constructors (e.g., Vector3 array format [x, y, z])
                            var constructor = field.FieldType.GetConstructors()
                                .FirstOrDefault(c => c.GetParameters().Length == arrayData.Count);

                            if (constructor != null)
                            {
                                var ctorParams = constructor.GetParameters();
                                object[] convertedArgs = new object[arrayData.Count];

                                for (int i = 0; i < arrayData.Count; i++)
                                {
                                    convertedArgs[i] = Convert.ChangeType(arrayData[i], ctorParams[i].ParameterType);
                                }

                                object complexObject = constructor.Invoke(convertedArgs);
                                field.SetValue(compInstance, complexObject);
                            }
                        }
                    }
                    else
                    {
                        // Primitive/Direct value conversions
                        object convertedVal = ConvertValue(rawVal, field.FieldType);
                        field.SetValue(compInstance, convertedVal);
                    }


                }
                catch (Exception ex)
                {
                    LogError($"Failed to parse field '{field.Name}' on '{compType.Name}' during map entity override: {ex.Message}");
                }
            }

            overrides[compType] = compInstance;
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