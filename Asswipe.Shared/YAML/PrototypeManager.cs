using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Shared.YAML;

public sealed partial class PrototypeManager : EngineClass
{
    public readonly IComponentRegistry ComponentRegistry;
    private readonly World _world;

    // Store blueprint templates directly
    private readonly Dictionary<string, EntityPrototype> _prototypes = new(StringComparer.OrdinalIgnoreCase);

    public readonly Dictionary<Type, Dictionary<string, IPrototype>> _dataPrototypes = new();
    private readonly Dictionary<string, Type> _prototypeTypes = new();

    // Reusable YamlDotNet instances configured with custom type converters
    private readonly IDeserializer _deserializer;
    private readonly ISerializer _serializer;

    private static readonly Type[] ConverterTypes = typeof(PrototypeManager).Assembly.GetTypes()
        .Where(t => typeof(IYamlTypeConverter).IsAssignableFrom(t)
                 && !t.IsInterface
                 && !t.IsAbstract
                 && t.GetConstructor(Type.EmptyTypes) != null)
        .ToArray();

    private static IDeserializer CreateDeserializer()
    {
        var builder = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties();
        foreach (var converterType in ConverterTypes)
            builder.WithTypeConverter((IYamlTypeConverter)Activator.CreateInstance(converterType)!);
        return YamlPolymorphicAttribute.Register(builder).Build();
    }

    private static ISerializer CreateSerializer() =>
        new SerializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .Build();

    public PrototypeManager(World world, IComponentRegistry componentRegistry)
    {
        _world = world;
        ComponentRegistry = componentRegistry;

        foreach (var converterType in ConverterTypes)
            LogInfo($"Registered YAML Type Converter: {converterType.Name}");

        _deserializer = CreateDeserializer();
        _serializer = CreateSerializer();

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
                catch { return Type.EmptyTypes; }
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

        string[] files = Directory.EnumerateFiles(directoryPath, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // Parse YAML files in parallel using per-thread YamlDotNet instances, then merge in deterministic file order.
        var parsedEntities = new List<EntityPrototype>?[files.Length];
        var parsedData = new List<(Type TargetType, IPrototype Proto)>?[files.Length];

        Parallel.For(0, files.Length,
            () => (Deserializer: CreateDeserializer(), Serializer: CreateSerializer()),
            (i, _, state) =>
            {
                string filePath = files[i];
                try
                {
                    string content = File.ReadAllText(filePath);
                    var rawList = state.Deserializer.Deserialize<List<Dictionary<string, object>>>(content);
                    if (rawList == null) return state;

                    List<EntityPrototype>? ents = null;
                    List<(Type, IPrototype)>? data = null;

                    foreach (var rawDoc in rawList)
                    {
                        if (!rawDoc.TryGetValue("type", out object? rawType) || rawType is not string typeName)
                        {
                            LogWarning($"Node missing string 'type' in '{filePath}'. Skipping.");
                            continue;
                        }

                        // 1. ENTITY BLUEPRINT ROUTE
                        if (typeName.Equals("entity", StringComparison.OrdinalIgnoreCase))
                        {
                            var bp = ParseBlueprintFromYamlData(rawDoc);
                            if (bp != null)
                            {
                                ents ??= new();
                                ents.Add(bp);
                            }
                        }
                        // 2. DATA PROTOTYPE ROUTE (e.g. "ShaderPrototype")
                        else if (_prototypeTypes.TryGetValue(char.ToUpperInvariant(typeName[0]) + typeName.Substring(1), out Type? targetType))
                        {
                            string yamlText = state.Serializer.Serialize(rawDoc);
                            if (state.Deserializer.Deserialize(yamlText, targetType) is IPrototype dataProto)
                            {
                                data ??= new();
                                data.Add((targetType, dataProto));
                            }
                        }
                        else
                        {
                            LogWarning($"Unknown prototype type '{typeName}' in '{filePath}'.");
                        }
                    }

                    parsedEntities[i] = ents;
                    parsedData[i] = data;
                }
                catch (Exception ex)
                {
                    LogError($"Failed to parse '{filePath}': {ex.Message}");
                }
                return state;
            },
            _ => { });

        var deferredEntityBlueprints = new List<EntityPrototype>();
        for (int i = 0; i < files.Length; i++)
        {
            if (parsedEntities[i] is { } ents)
                deferredEntityBlueprints.AddRange(ents);
            if (parsedData[i] is { } data)
            {
                foreach (var (targetType, dataProto) in data)
                {
                    _dataPrototypes[targetType][dataProto.ID] = dataProto;
                    LogInfo($"Registered Data Prototype [{targetType.Name}]: '{dataProto.ID}'");
                }
            }
        }

        // 3. BUILD ENTITY BLUEPRINTS (Resolving Parent Inheritance)
        // Parents before children at every depth (HumanBody > PlayerEntity > ArmoredFoe), so a grandchild inherits what its
        // parent inherited.
        var byId = new Dictionary<string, EntityPrototype>(StringComparer.Ordinal);
        foreach (var b in deferredEntityBlueprints) byId[b.ID] = b;
        int Depth(EntityPrototype b)
        {
            int d = 0;
            for (var cur = b; d < 32 && !string.IsNullOrEmpty(cur.Parent) && byId.TryGetValue(cur.Parent, out var parent); cur = parent) d++;
            return d;
        }
        foreach (var bp in deferredEntityBlueprints.OrderBy(Depth))
        {
            BuildBlueprint(bp);
            RegisterWeaponComponent(bp);
        }
    }

    /// <summary>
    /// A weapon authored as an entity: its <c>CombatWeapon</c> component holds the combat data (kind, damage, moves, zones,
    /// pose graph: every field of a <c>combatWeapon</c> document) and registers as that combat weapon, so the combat systems
    /// keep reading <see cref="Prototypes.Combat.CombatWeaponPrototype"/> while the data lives on the weapon entity.
    /// </summary>
    public List<Prototypes.Combat.AttackDefinition> CopyGraph(Prototypes.Combat.CombatGraphPrototype graph) =>
        _deserializer.Deserialize<List<Prototypes.Combat.AttackDefinition>>(_serializer.Serialize(graph.PoseGraph));

    private void RegisterWeaponComponent(EntityPrototype bp)
    {
        var key = bp.Components.Keys.FirstOrDefault(k => string.Equals(k, "CombatWeapon", StringComparison.OrdinalIgnoreCase));
        if (key == null) return;
        try
        {
            // The weapon's data is split by function: CombatWeapon (identity, kind, hands), MeleeWeapon (swings, guard, zones, pose
            // graph) and RangedWeapon (ammo, magazine, draw). One weapon can carry both. The combat systems read them as one record.
            var fields = new Dictionary<string, object>();
            foreach (var part in new[] { "CombatWeapon", "MeleeWeapon", "RangedWeapon" })
            {
                var k = bp.Components.Keys.FirstOrDefault(c => string.Equals(c, part, StringComparison.OrdinalIgnoreCase));
                if (k == null) continue;
                foreach (var kv in bp.Components[k])
                    if (kv.Key != "type") fields[kv.Key] = kv.Value;
            }
            if (!fields.ContainsKey("id")) fields["id"] = bp.ID;
            // A weapon names the shared pose graph it fights from; each weapon gets its own copy of the nodes.
            if (fields.TryGetValue("graph", out var graphId) && graphId is string gid && !fields.ContainsKey("poseGraph"))
            {
                if (_dataPrototypes[typeof(Prototypes.Combat.CombatGraphPrototype)].TryGetValue(gid, out var g) && g is Prototypes.Combat.CombatGraphPrototype graph)
                {
                    fields["poseGraph"] = graph.PoseGraph;
                    if (!fields.ContainsKey("movesetPenalty")) fields["movesetPenalty"] = graph.MovesetPenalty;
                }
                else LogWarning($"Weapon '{bp.ID}' names unknown combat graph '{gid}'.");
            }
            var weapon = _deserializer.Deserialize<Prototypes.Combat.CombatWeaponPrototype>(_serializer.Serialize(fields));
            // The Weapon Editor's melee function, when authored, is laid over the component's data.
            if (_dataPrototypes.TryGetValue(typeof(Prototypes.Combat.WeaponDefinitionPrototype), out var defs)
                && defs.TryGetValue(weapon.ID, out var defObj) && defObj is Prototypes.Combat.WeaponDefinitionPrototype def && def.Melee is { } m)
            {
                weapon.DamageType = m.DamageType; weapon.MassKg = m.MassKg; weapon.SwingSpeed = m.SwingSpeed;
                weapon.DamageMultiplier = m.DamageMultiplier; weapon.Sharpness = m.Sharpness; weapon.Reach = m.Reach;
                if (m.SocketPair.Count > 0) weapon.SocketPair = new List<Prototypes.Combat.ZoneKind>(m.SocketPair);
            }
            _dataPrototypes[typeof(Prototypes.Combat.CombatWeaponPrototype)][weapon.ID] = weapon;
            LogInfo($"Registered Combat Weapon from entity '{bp.ID}': '{weapon.ID}'");
        }
        catch (Exception ex)
        {
            LogError($"Weapon component of '{bp.ID}' failed: {ex.Message}");
        }
    }

    private void BuildBlueprint(EntityPrototype bp)
    {
        foreach (var (key, fields) in bp.Components)
            if (Merges(key)) bp.Own[key] = fields;
        if (!string.IsNullOrEmpty(bp.Parent) && _prototypes.TryGetValue(bp.Parent, out EntityPrototype? parentBp))
        {
            foreach (var (compKey, compVal) in parentBp.Components)
            {
                if (!bp.Components.ContainsKey(compKey))
                {
                    bp.Components[compKey] = compVal;
                }
                else if (bp.Own.TryGetValue(compKey, out var own))
                {
                    bp.Components[compKey] = Merged(compVal, own);
                }
            }
        }

        _prototypes[bp.ID] = bp;
        LogInfo($"Cached Entity Prototype Blueprint: '{bp.ID}'");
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

    /// <summary>Ids of all loaded entity prototypes (after parent inheritance was resolved).</summary>
    public IEnumerable<string> EntityPrototypeIds => _prototypes.Keys;

    public bool HasEntityPrototype(string id) => _prototypes.ContainsKey(id);

    /// <summary>All loaded data prototypes of type <typeparamref name="T"/>.</summary>
    public IEnumerable<T> EnumeratePrototypes<T>() where T : class, IPrototype =>
        _dataPrototypes.TryGetValue(typeof(T), out var dict) ? dict.Values.Cast<T>() : Enumerable.Empty<T>();

    public T Index<T>(string id) where T : class, IPrototype
    {
        if (_dataPrototypes.TryGetValue(typeof(T), out var dict) &&
            dict.TryGetValue(id, out var proto))
        {
            return (T)proto;
        }
        throw new KeyNotFoundException($"Prototype [{typeof(T).Name}] with ID '{id}' was not found!");
    }

    public T? TryIndex<T>(string id) where T : class, IPrototype
    {
        if (_dataPrototypes.TryGetValue(typeof(T), out var dict) &&
            dict.TryGetValue(id, out var proto))
        {
            return (T)proto;
        }
        return null;
    }
}