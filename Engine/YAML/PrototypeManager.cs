using System.Reflection;
using Asswipe.Engine.Prototypes;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Engine.YAML;

public class PrototypeManager
{
    private readonly World _world;
    private readonly IComponentRegistry _componentRegistry;
    private readonly Dictionary<string, Entity> _prototypes = new();
    private readonly Dictionary<Type, Dictionary<string, IPrototype>> _dataPrototypes = new();
    private readonly Dictionary<string, Type> _prototypeTypes = new();

    public PrototypeManager(World world, IComponentRegistry componentRegistry)
    {
        _world = world;
        _componentRegistry = componentRegistry;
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
            Console.Error.WriteLine($"[PrototypeManager Error] Directory not found: '{directoryPath}'");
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
                        Console.Error.WriteLine($"[PrototypeManager Warning] Node missing string 'type' in '{filePath}'. Skipping.");
                        continue;
                    }

                    // 1. DATA PROTOTYPE ROUTE (e.g. "MartialArts", "Recipe", "Tile")
                    if (_prototypeTypes.TryGetValue(typeName, out Type? targetType))
                    {
                        // Convert raw dictionary back to YAML text, then deserialize directly into target class
                        string yamlText = serializer.Serialize(rawDoc);
                        if (deserializer.Deserialize(yamlText, targetType) is IPrototype dataProto)
                        {
                            _dataPrototypes[targetType][dataProto.ID] = dataProto;
                            Console.WriteLine($"[PrototypeManager] Registered Data Prototype [{targetType.Name}]: '{dataProto.ID}'");
                        }
                    }
                    // 2. FLECS ENTITY BLUEPRINT ROUTE
                    else if (typeName.Equals("Entity", StringComparison.OrdinalIgnoreCase))
                    {
                        var bp = ParseBlueprintFromYamlData(rawDoc);
                        if (bp != null)
                        {
                            deferredEntityBlueprints.Add(bp);
                        }
                    }
                    else
                    {
                        Console.Error.WriteLine($"[PrototypeManager Warning] Unknown prototype type '{typeName}' in '{filePath}'.");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[PrototypeManager Error] Failed to parse '{filePath}': {ex.Message}");
            }
        }

        // 3. BUILD FLECS PREFABS
        // Sort so base entity prefabs build before child prefabs
        foreach (var bp in deferredEntityBlueprints.OrderBy(b => string.IsNullOrEmpty(b.Parent) ? 0 : 1))
        {
            BuildFlecsPrefab(bp, deserializer, serializer);
        }
    }

    public Entity SpawnFromPrototype(ProtoId<EntityPrototype> protoName, Dictionary<string, object>? fieldOverrides = null)
    {
        if (!_prototypes.TryGetValue(protoName, out Entity prefab))
        {
            Console.Error.WriteLine($"[PrototypeManager Error] Prototype '{protoName}' does not exist!");
            return default;
        }

        Entity newEntity = _world.Entity().IsA(prefab);

        // If no overrides were provided, Flecs handles component inheritance automatically via IsA()
        if (fieldOverrides == null || fieldOverrides.Count == 0)
        {
            return newEntity;
        }

        MethodInfo? hasGenericDef = typeof(Entity).GetMethods()
            .FirstOrDefault(m => m.Name == "Has"
                              && m.IsGenericMethod
                              && m.GetGenericArguments().Length == 1
                              && m.GetParameters().Length == 0);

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

        if (hasGenericDef == null || getGenericDef == null || setGenericDef == null)
            return newEntity;

        foreach (var pair in _componentRegistry.ComponentTypes)
        {
            Type compType = pair.Value;
            FieldInfo[] fields = compType.GetFields(BindingFlags.Public | BindingFlags.Instance);

            // 1. SKIP TAGS / EMPTY COMPONENTS IMMEDIATELY
            // Tags have no fields, so field overrides can never apply to them.
            if (fields.Length == 0) continue;

            // 2. Check if the entity has the component (inherited via IsA or direct)
            MethodInfo hasMethod = hasGenericDef.MakeGenericMethod(compType);
            bool hasComponent = (bool)hasMethod.Invoke(newEntity, null)!;

            if (!hasComponent) continue;

            // 3. Safely call Get<T>() now that we know fields.Length > 0
            object? componentInstance = getGenericDef.MakeGenericMethod(compType).Invoke(newEntity, null);
            if (componentInstance == null) continue;

            bool componentWasMutated = false;

            foreach (FieldInfo field in fields)
            {
                string fieldNameLower = field.Name.ToLowerInvariant();

                if (fieldOverrides.TryGetValue(fieldNameLower, out object? overrideValue) && overrideValue != null)
                {
                    try
                    {
                        if (field.FieldType == typeof(System.Numerics.Vector3) && overrideValue is System.Numerics.Vector3 vec)
                        {
                            field.SetValue(componentInstance, vec);
                        }
                        else
                        {
                            field.SetValue(componentInstance, Convert.ChangeType(overrideValue, field.FieldType));
                        }
                        componentWasMutated = true;
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"[PrototypeManager Error] Failed to override field '{field.Name}' on '{compType.Name}': {ex.Message}");
                    }
                }
            }

            // 4. Write back the overridden struct to the entity instance
            if (componentWasMutated)
            {
                setGenericDef.MakeGenericMethod(compType).Invoke(newEntity, new[] { componentInstance });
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
            if (!_componentRegistry.TryGetType(pair.Key, out Type type))
            {
                Console.Error.WriteLine($"[YAML Error] Could not map shorthand name '{pair.Key}' to any project component struct.");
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
                    Console.Error.WriteLine($"[YAML Warning] Unknown field '{rawKey}' specified for component '{type.Name}' on prototype '{bp.ID}'. Skipping.");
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
                                Console.Error.WriteLine($"[YAML Error] Could not find matching constructor ({arrayData.Count} args) on '{field.FieldType.Name}'");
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
                    Console.Error.WriteLine($"[YAML Error] Failed to parse field '{field.Name}' on '{type.Name}': {ex.Message}");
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
                        Console.Error.WriteLine($"[PrototypeManager Error] prefab.Get<{type.Name}>() returned null!");
                    }
                }
            }
        }

        _prototypes[bp.ID] = prefab;
        Console.WriteLine($"[PrototypeManager] Cached Entity Prototype: '{bp.ID}'");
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