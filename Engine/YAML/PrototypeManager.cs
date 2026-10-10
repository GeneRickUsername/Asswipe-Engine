using System.Reflection;
using Asswipe.Engine.Graphics.Buffers;
using Asswipe.Engine.Graphics.Pipelines;
using Asswipe.Engine.Graphics.Vulkan;
using Asswipe.Engine.Managers;
using Asswipe.Engine.Prototypes;
using Silk.NET.Vulkan;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Engine.YAML;

public class PrototypeManager : EngineClass
{
    public readonly IComponentRegistry ComponentRegistry;
    private readonly World _world;
    private readonly Dictionary<string, Entity> _prototypes = new();
    private readonly Dictionary<Type, Dictionary<string, IPrototype>> _dataPrototypes = new();
    private readonly Dictionary<string, Type> _prototypeTypes = new();

    public PrototypeManager(World world, IComponentRegistry componentRegistry)
    {
        _world = world;
        ComponentRegistry = componentRegistry;
        RegisterPrototypeTypes();
    }

    /// <summary>
    /// Automatically finds all implementations of IPrototype in your loaded assemblies.
    /// </summary>
    private void RegisterPrototypeTypes()
    {
        var types = AppDomain.CurrentDomain.GetAssemblies()
            .SelectMany(a => a.GetTypes())
            .Where(t => typeof(IPrototype).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract);

        foreach (var type in types)
        {
            // By default, match type name or strip "Prototype" suffix
            // e.g. "MartialArtsPrototype" maps to "MartialArts"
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

    public Entity SpawnFromPrototype(ProtoId<EntityPrototype> protoName, Dictionary<Type, Dictionary<string, object>>? componentOverrides = null)
    {
        if (!_prototypes.TryGetValue(protoName, out Entity prefab))
        {
            LogError($"Prototype '{protoName}' does not exist!");
            return default;
        }

        Entity newEntity = _world.Entity().IsA(prefab);

        if (componentOverrides == null || componentOverrides.Count == 0)
        {
            return newEntity;
        }

        MethodInfo? getGenericDef = typeof(Entity).GetMethods()
            .FirstOrDefault(m => m.Name == "Get"
                              && m.IsGenericMethod
                              && m.GetGenericArguments().Length == 1
                              && m.GetParameters().Length == 0);

        MethodInfo? setGenericDef = typeof(Entity).GetMethods()
            .FirstOrDefault(m => m.Name == "Set"
                              && m.IsGenericMethod
                              && m.GetGenericArguments().Length == 1
                              && m.GetParameters().Length == 1);

        if (getGenericDef == null || setGenericDef == null)
            return newEntity;

        foreach (var (compType, fieldOverrides) in componentOverrides)
        {
            if (fieldOverrides == null || fieldOverrides.Count == 0) continue;

            try
            {
                // 1. Get current component instance from entity, or construct a new default one
                object componentInstance = getGenericDef.MakeGenericMethod(compType).Invoke(newEntity, null)
                                           ?? Activator.CreateInstance(compType)!;

                var fieldMap = compType.GetFields(BindingFlags.Public | BindingFlags.Instance).ToDictionary(f => f.Name.ToLowerInvariant(), f => f);
                bool mutated = false;

                // 2. Apply each field override to the component instance
                foreach (var (rawFieldName, overrideVal) in fieldOverrides)
                {
                    if (overrideVal == null) continue;

                    if (fieldMap.TryGetValue(rawFieldName.ToLowerInvariant(), out FieldInfo? field))
                    {
                        object convertedVal;

                        // 1. Direct assignment if types match or field is assignable
                        if (field.FieldType.IsInstanceOfType(overrideVal))
                        {
                            convertedVal = overrideVal;
                        }
                        // 2. Handle array/list conversions to Vector3/Vector2 constructors
                        else if (overrideVal is System.Collections.IList listData)
                        {
                            var constructor = field.FieldType.GetConstructors()
                                .FirstOrDefault(c => c.GetParameters().Length == listData.Count);

                            if (constructor != null)
                            {
                                var ctorParams = constructor.GetParameters();
                                object[] ctorArgs = new object[listData.Count];
                                for (int i = 0; i < listData.Count; i++)
                                {
                                    ctorArgs[i] = Convert.ChangeType(listData[i], ctorParams[i].ParameterType);
                                }
                                convertedVal = constructor.Invoke(ctorArgs);
                            }
                            else
                            {
                                throw new InvalidCastException($"Cannot convert IList to {field.FieldType.Name}");
                            }
                        }
                        // 3. Fallback to Convert.ChangeType for primitives / simple types
                        else
                        {
                            convertedVal = Convert.ChangeType(overrideVal, field.FieldType);
                        }

                        field.SetValue(componentInstance, convertedVal);
                        mutated = true;
                    }
                }

                // 3. Write mutated struct/class back to Flecs
                if (mutated)
                {
                    setGenericDef.MakeGenericMethod(compType).Invoke(newEntity, new[] { componentInstance });
                }
            }
            catch (Exception ex)
            {
                LogError($"Failed to apply override for component '{compType.Name}': {ex.Message}");
            }
        }

        return newEntity;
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

    private void BuildFlecsPrefab(EntityPrototype bp, IDeserializer deserializer, ISerializer serializer)
    {
        Entity prefab = _world.Prefab(bp.ID);

        if (!string.IsNullOrEmpty(bp.Parent) && _prototypes.TryGetValue(bp.Parent, out Entity parentPrefab))
        {
            prefab.IsA(parentPrefab);
        }

        foreach (var pair in bp.Components)
        {
            if (!ComponentRegistry.TryGetType(pair.Key, out Type type))
            {
                LogError($"Could not map shorthand name '{pair.Key}' to any project component struct.");
                continue;
            }


            object instance = Activator.CreateInstance(type)!;
            var fieldsData = pair.Value;

            var fieldMap = type.GetFields(BindingFlags.Public | BindingFlags.Instance).ToDictionary(f => f.Name.ToLowerInvariant(), f => f);

            foreach (var (rawKey, rawVal) in fieldsData)
            {
                if (rawKey == "type" || rawVal == null) continue;

                string keyLower = rawKey.ToLowerInvariant();

                if (!fieldMap.TryGetValue(keyLower, out var field))
                {
                    LogWarning($"Unknown field '{rawKey}' specified for component '{type.Name}' on prototype '{bp.ID}'. Skipping.");
                    continue;
                }


                try
                {
                    bool isListType = typeof(System.Collections.IList).IsAssignableFrom(field.FieldType);

                    if (rawVal is List<object> arrayData)
                    {
                        if (isListType)
                        {
                            // 1. HANDLE LISTS (e.g. List<ChildSpawnData>)
                            Type elementType = field.FieldType.IsGenericType
                                ? field.FieldType.GetGenericArguments()[0]
                                : typeof(object);

                            var listInstance = (System.Collections.IList)Activator.CreateInstance(field.FieldType)!;

                            foreach (var elementRaw in arrayData)
                            {
                                if (elementRaw is Dictionary<object, object> elemDict)
                                {
                                    // Element is a nested object mapping (e.g. ChildSpawnData)
                                    object elemInstance = Activator.CreateInstance(elementType)!;
                                    var elemFieldMap = elementType.GetFields(BindingFlags.Public | BindingFlags.Instance)
                                        .ToDictionary(f => f.Name.ToLowerInvariant(), f => f);

                                    foreach (var (k, v) in elemDict)
                                    {
                                        string kLower = k.ToString()!.ToLowerInvariant();
                                        if (elemFieldMap.TryGetValue(kLower, out var elemField) && v != null)
                                        {
                                            // Convert YamlDotNet deserialized types or ProtoIdYamlConverter if needed
                                            object convertedElemVal = ConvertValue(v, elemField.FieldType, deserializer, serializer);
                                            elemField.SetValue(elemInstance, convertedElemVal);
                                        }
                                    }
                                    listInstance.Add(elemInstance);
                                }
                                else
                                {
                                    // Element is a primitive/string (e.g. List<string> or List<ProtoId<EntityPrototype>>)
                                    object convertedElemVal = ConvertValue(elementRaw, elementType, deserializer, serializer);
                                    listInstance.Add(convertedElemVal);
                                }
                            }

                            field.SetValue(instance, listInstance);
                        }
                        else if (!field.FieldType.IsPrimitive && field.FieldType != typeof(string))
                        {
                            // 2. HANDLE STRUCTS/CONSTRUCTORS (e.g. Vector3, Quaternion)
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
                                field.SetValue(instance, complexObject);
                            }
                            else
                            {
                                LogError($"Could not find matching constructor ({arrayData.Count} args) on '{field.FieldType.Name}'");
                            }
                        }
                    }
                    else
                    {
                        object convertedVal = ConvertValue(rawVal, field.FieldType, deserializer, serializer);
                        field.SetValue(instance, convertedVal);
                    }
                }
                catch (Exception ex)
                {
                    LogError($"Failed to parse field '{field.Name}' on '{type.Name}': {ex.Message}");
                }
            }

            FieldInfo[] fields = type.GetFields(BindingFlags.Public | BindingFlags.Instance);

            if (fields.Length == 0)
            {
                // COMPONENT IS EMPTY (TAG) - Use Add<T>() instead of Set<T>()
                MethodInfo? addGenericDef = typeof(Entity).GetMethods()
                    .FirstOrDefault(m => m.Name == "Add"
                                      && m.IsGenericMethod
                                      && m.GetParameters().Length == 0);

                if (addGenericDef != null)
                {
                    MethodInfo addMethod = addGenericDef.MakeGenericMethod(type);
                    addMethod.Invoke(prefab, null);
                }
            }
            else
            {
                // COMPONENT HAS DATA - Use Set<T>(instance)
                MethodInfo? setGenericDef = typeof(Entity).GetMethods()
                    .FirstOrDefault(m => m.Name == "Set"
                                      && m.IsGenericMethod
                                      && m.GetParameters().Length == 1);

                MethodInfo? getGenericDef = typeof(Entity).GetMethods()
                    .FirstOrDefault(m => m.Name == "Get"
                                      && m.IsGenericMethod
                                      && m.GetParameters().Length == 0);

                if (setGenericDef != null && getGenericDef != null)
                {
                    MethodInfo setMethod = setGenericDef.MakeGenericMethod(type);
                    setMethod.Invoke(prefab, new[] { instance }); // Segfault avoided

                    MethodInfo getMethod = getGenericDef.MakeGenericMethod(type);
                    object? storedComponent = getMethod.Invoke(prefab, null);

                    if (storedComponent != null)
                    {
                        /*

                        Console.WriteLine($"[PrototypeManager] Adding Component '{type.Name}' to Entity Prototype '{bp.ID}'");
                        foreach (FieldInfo fieldInfo in fields)
                        {
                            object? val = fieldInfo.GetValue(storedComponent);

                            if (val == null)
                            {
                                Console.WriteLine($"   └── {fieldInfo.Name} ({fieldInfo.FieldType.Name}): null");
                            }
                            // 1. DICTIONARIES
                            else if (val is System.Collections.IDictionary dict)
                            {
                                Console.WriteLine($"   └── {fieldInfo.Name} ({fieldInfo.FieldType.Name}) [Count: {dict.Count}]:");
                                foreach (System.Collections.DictionaryEntry entry in dict)
                                {
                                    Console.WriteLine($"       ├── [{entry.Key}]: {FormatValue(entry.Value)}");
                                }
                            }
                            // 2. LISTS & ARRAYS (excluding string which is also IEnumerable)
                            else if (val is System.Collections.IEnumerable list && val is not string)
                            {
                                var items = list.Cast<object?>().ToList();
                                Console.WriteLine($"   └── {fieldInfo.Name} ({fieldInfo.FieldType.Name}) [Count: {items.Count}]:");

                                for (int i = 0; i < items.Count; i++)
                                {
                                    Console.WriteLine($"       ├── [{i}]: {FormatValue(items[i])}");
                                }
                            }
                            // 3. STANDARD PRIMITIVES & STRUCTS
                            else
                            {
                                Console.WriteLine($"   └── {fieldInfo.Name} ({fieldInfo.FieldType.Name}): {val}");
                            }
                        }
                        */
                    }
                    else
                    {
                        LogError($"prefab.Get<{type.Name}>() returned null!");
                    }
                }
            }
        }

        _prototypes[bp.ID] = prefab;
        LogInfo($"Cached Entity Prototype: '{bp.ID}'");
    }

    /// <summary>
    /// Finds all loaded ShaderPrototypes and compiles them into active Vulkan Pipelines.
    /// </summary>
    public void CompileShaderPrototypes(
        Vk vk,
        Device device,
        Format colorFormat,
        Format depthFormat,
        VulkanPipelineManager pipelineManager,
        params DescriptorSetLayout[] defaultDescriptorSetLayouts)
    {
        if (!_dataPrototypes.TryGetValue(typeof(ShaderPrototype), out var shaderDict))
        {
            LogInfo("[PrototypeManager] No ShaderPrototypes registered to compile.");
            return;
        }

        foreach (var (id, protoObj) in shaderDict)
        {
            var proto = (ShaderPrototype)protoObj;

            // Load SPIR-V Bytes from Disk
            byte[] vertSpirv = File.ReadAllBytes(proto.VertexShaderPath);
            byte[]? fragSpirv = !string.IsNullOrEmpty(proto.FragmentShaderPath)
                ? File.ReadAllBytes(proto.FragmentShaderPath)
                : null;

            // Pack Configuration
            var config = new FoxPipelineFactory.PipelineConfig(
                CullMode: proto.CullMode,
                DepthTest: proto.DepthTest,
                DepthWrite: proto.DepthWrite,
                DepthOp: proto.DepthCompareOp,
                BlendEnable: proto.BlendEnable,
                AdditiveBlend: proto.AdditiveBlend,
                PushConstantSize: proto.PushConstantSize,
                PushStages: proto.PushConstantStages
            );

            // Build Graphics Pipeline via FoxPipelineFactory
            var builder = FoxPipelineFactory.BuildGraphicsPipeline(
                vk,
                device,
                vertSpirv,
                fragSpirv,
                new[] { colorFormat },
                depthFormat,
                config,
                defaultDescriptorSetLayouts,
                Vertex.GetBindingDescription(),
                Vertex.GetAttributeDescriptions()
            );

            // Register compiled pipeline into PipelineManager under prototype ID
            pipelineManager.RegisterPipeline(id, builder);
            LogInfo($"[PrototypeManager] Successfully compiled procedural shader pipeline: '{id}'");
        }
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

    private static string ToCamelCase(string str)
    {
        if (string.IsNullOrEmpty(str) || char.IsLower(str[0]))
            return str;

        return char.ToLowerInvariant(str[0]) + str[1..];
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

    private static string FormatValue(object? item)
    {
        if (item == null) return "null";

        Type itemType = item.GetType();

        // If it's a primitive, enum, string, or Vector/Quaternion, display directly
        if (itemType.IsPrimitive || itemType == typeof(string) || itemType.IsEnum || itemType.Namespace?.StartsWith("System.Numerics") == true)
        {
            return item.ToString() ?? "null";
        }

        // Expand public fields of complex nested structs/classes (e.g. ChildSpawnData)
        var fields = itemType.GetFields(BindingFlags.Public | BindingFlags.Instance);
        var properties = itemType.GetProperties(BindingFlags.Public | BindingFlags.Instance);

        if (fields.Length > 0 || properties.Length > 0)
        {
            var members = new List<string>();

            foreach (var f in fields)
                members.Add($"{f.Name} = {f.GetValue(item)}");

            foreach (var p in properties)
                if (p.CanRead && p.GetIndexParameters().Length == 0)
                    members.Add($"{p.Name} = {p.GetValue(item)}");

            return $"{itemType.Name} {{ {string.Join(", ", members)} }}";
        }

        return item.ToString() ?? "null";
    }
}