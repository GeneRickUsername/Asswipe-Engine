using System.Reflection;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Engine.YAML;

public class PrototypeManager
{
    private readonly World _world;
    private readonly IComponentRegistry _componentRegistry;
    private readonly Dictionary<string, Entity> _prototypes = new();

    public PrototypeManager(World world, IComponentRegistry componentRegistry)
    {
        _world = world;
        _componentRegistry = componentRegistry;
    }

    public void LoadPrototypesFromDirectory(string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            Console.Error.WriteLine($"[PrototypeManager Error] Directory not found: '{directoryPath}'");
            return;
        }

        var deferredPrototypes = new List<YamlEntityBlueprint>();
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .Build();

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
                    var bp = ParseBlueprintFromYamlData(rawDoc);
                    if (bp != null) deferredPrototypes.Add(bp);
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[PrototypeManager Error] Failed to parse '{filePath}': {ex.Message}");
            }
        }

        // Instantiates base prefabs first, then inherited prefabs
        foreach (var bp in deferredPrototypes.OrderBy(b => string.IsNullOrEmpty(b.Parent) ? 0 : 1))
        {
            BuildFlecsPrefab(bp);
        }
    }

    public Entity SpawnFromPrototype(string protoName, Dictionary<string, object>? fieldOverrides = null)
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

    private YamlEntityBlueprint? ParseBlueprintFromYamlData(Dictionary<string, object> doc)
    {
        if (!doc.TryGetValue("type", out var typeObj) || typeObj?.ToString() != "entity") return null;
        if (!doc.TryGetValue("id", out var idObj) || idObj == null) return null;

        var bp = new YamlEntityBlueprint { Id = idObj.ToString()! };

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

    private void BuildFlecsPrefab(YamlEntityBlueprint bp)
    {
        Entity prefab = _world.Prefab(bp.Id);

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
                    Console.Error.WriteLine($"[YAML Warning] Unknown field '{rawKey}' specified for component '{type.Name}' on prototype '{bp.Id}'. Skipping.");
                    continue;
                }

                try
                {
                    if (rawVal is List<object> arrayData && !field.FieldType.IsPrimitive && field.FieldType != typeof(string))
                    {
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
                            continue;
                        }
                    }
                    else
                    {
                        object convertedValue = Convert.ChangeType(rawVal, field.FieldType);
                        field.SetValue(instance, convertedValue);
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
                        foreach (FieldInfo fieldInfo in fields)
                        {
                            object? val = fieldInfo.GetValue(storedComponent);
                            // Console.WriteLine($"   └── {fieldInfo.Name} ({fieldInfo.FieldType.Name}): {val}");
                        }
                    }
                    else
                    {
                        Console.Error.WriteLine($"[PrototypeManager Error] prefab.Get<{type.Name}>() returned null!");
                    }
                }
            }
        }

        _prototypes[bp.Id] = prefab;
        Console.WriteLine($"[PrototypeManager] Cached Entity Prototype: '{bp.Id}'");
    }


    private static string ToCamelCase(string str)
    {
        if (string.IsNullOrEmpty(str) || char.IsLower(str[0]))
            return str;

        return char.ToLowerInvariant(str[0]) + str[1..];
    }
}