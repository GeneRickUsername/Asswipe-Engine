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
    private readonly Dictionary<string, Type> _prototypeTypes = new(StringComparer.OrdinalIgnoreCase);

    // Raw YAML dictionaries preserved for data prototypes so later overlay `patch: true` documents can deep-merge cleanly.
    private readonly Dictionary<Type, Dictionary<string, Dictionary<string, object>>> _rawDataPrototypes = new();

    // Tombstones recorded by `delete: true` or `type: prototypeDelete`.
    private readonly HashSet<string> _deletedEntityIds = new(StringComparer.OrdinalIgnoreCase);

    // Reusable YamlDotNet instances configured with custom type converters
    private readonly IDeserializer _deserializer;
    private readonly ISerializer _serializer;

    private static Type[] ResolveConverterTypes() =>
        AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => a != typeof(IYamlTypeConverter).Assembly)
            .SelectMany(a =>
            {
                try { return a.GetTypes(); }
                catch { return Type.EmptyTypes; }
            })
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
        foreach (var converterType in ResolveConverterTypes())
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

        foreach (var converterType in ResolveConverterTypes())
            LogInfo($"Registered YAML Type Converter: {converterType.Name}");

        _deserializer = CreateDeserializer();
        _serializer = CreateSerializer();

        RegisterPrototypeTypes();
    }

    /// <summary>
    /// Automatically finds all implementations of IPrototype across all loaded assemblies (including game modules).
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
            _dataPrototypes[type] = new Dictionary<string, IPrototype>(StringComparer.OrdinalIgnoreCase);
            _rawDataPrototypes[type] = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private sealed record ParsedFileResult(
        List<EntityPrototype>? Entities,
        List<(Type TargetType, string Id, bool IsPatch, bool IsDelete, Dictionary<string, object> RawDoc)>? DataDocs,
        List<string>? DeletedEntityIds,
        List<YamlPatchOps.PrototypeDeleteRule>? DeleteRules);

    public void LoadPrototypesFromDirectory(string directoryPath) =>
        LoadPrototypesFromDirectories(new[] { directoryPath });

    /// <summary>
    /// Loads YAML prototypes from multiple ordered directories (e.g. engine base <c>Assets/Prototypes</c> followed by
    /// game overlay <c>TheSecretOfTheIsland/Assets/Prototypes</c>). Later directories can inherit from, patch
    /// (<c>patch: true</c>), remove components/list items (<c>!Remove</c>), or delete (<c>delete: true</c> /
    /// <c>type: prototypeDelete</c>) prototypes defined in earlier directories.
    /// </summary>
    public void LoadPrototypesFromDirectories(IEnumerable<string> directoryPaths)
    {
        var fileList = new List<string>();
        foreach (string directoryPath in directoryPaths)
        {
            if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            {
                LogError($"Directory not found: '{directoryPath}'");
                continue;
            }

            var filesInDir = Directory.EnumerateFiles(directoryPath, "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
            fileList.AddRange(filesInDir);
        }

        if (fileList.Count == 0) return;
        string[] files = fileList.ToArray();

        // Parse YAML files in parallel using YamlStream AST (preserving !Remove, !Index:N, !Replace tags),
        // then apply definitions, patches, inheritance, and deletions in deterministic directory + file order.
        var parsed = new ParsedFileResult?[files.Length];

        Parallel.For(0, files.Length, i =>
        {
            string filePath = files[i];
            try
            {
                string content = File.ReadAllText(filePath);
                parsed[i] = ParseYamlFile(content, filePath);
            }
            catch (Exception ex)
            {
                LogError($"Failed to parse '{filePath}': {ex.Message}");
            }
        });

        ApplyParsedResults(parsed);
    }

    /// <summary>Loads prototypes/patches/deletions directly from raw YAML text (useful for tests and hot-reload).</summary>
    public void LoadPrototypesFromText(string yamlContent, string sourceName = "<memory>")
    {
        var result = ParseYamlFile(yamlContent, sourceName);
        if (result != null) ApplyParsedResults(new[] { result });
    }

    private ParsedFileResult? ParseYamlFile(string content, string filePath)
    {
        var rawList = YamlPatchOps.ParseDocumentList(content);
        if (rawList == null) return null;

        List<EntityPrototype>? ents = null;
        List<(Type, string, bool, bool, Dictionary<string, object>)>? data = null;
        List<string>? deletedEntities = null;
        List<YamlPatchOps.PrototypeDeleteRule>? deleteRules = null;

        foreach (var rawDoc in rawList)
        {
            if (!rawDoc.TryGetValue("type", out object? rawType) || rawType is not string typeName || string.IsNullOrWhiteSpace(typeName))
            {
                LogWarning($"Node missing string 'type' in '{filePath}'. Skipping.");
                continue;
            }

            // 0. BULK PROTOTYPE DELETE RULE (tombstone list)
            if (typeName.Equals("prototypeDelete", StringComparison.OrdinalIgnoreCase))
            {
                deleteRules ??= new();
                deleteRules.Add(ParseDeleteRule(rawDoc));
                continue;
            }

            bool isDelete = rawDoc.TryGetValue("delete", out var delObj) && YamlPatchOps.IsTruthy(delObj);
            bool isPatch = (rawDoc.TryGetValue("partial", out var partObj) && YamlPatchOps.IsTruthy(partObj))
                        || (rawDoc.TryGetValue("patch", out var patchObj) && YamlPatchOps.IsTruthy(patchObj))
                        || (rawDoc.TryGetValue("override", out var ovrObj) && YamlPatchOps.IsTruthy(ovrObj));

            // 1. ENTITY BLUEPRINT ROUTE
            if (typeName.Equals("entity", StringComparison.OrdinalIgnoreCase))
            {
                if (isDelete)
                {
                    if (rawDoc.TryGetValue("id", out var idObj) && idObj is string idStr && !string.IsNullOrWhiteSpace(idStr))
                    {
                        deletedEntities ??= new();
                        deletedEntities.Add(idStr);
                    }
                    continue;
                }

                var bp = ParseBlueprintFromYamlData(rawDoc, isPatch);
                if (bp != null)
                {
                    ents ??= new();
                    ents.Add(bp);
                }
            }
            // 2. DATA PROTOTYPE ROUTE (e.g. "biome", "shader", "dialogueTopic", ...)
            else if (_prototypeTypes.TryGetValue(typeName, out Type? targetType))
            {
                string id = rawDoc.TryGetValue("id", out var idObj) ? (idObj?.ToString() ?? string.Empty) : string.Empty;
                var cleanDoc = new Dictionary<string, object>();
                foreach (var (k, v) in rawDoc)
                {
                    if (k is "patch" or "override" or "delete") continue;
                    if (v != null) cleanDoc[k] = v;
                }
                data ??= new();
                data.Add((targetType, id, isPatch, isDelete, cleanDoc));
            }
            else
            {
                LogWarning($"Unknown prototype type '{typeName}' in '{filePath}'.");
            }
        }

        return new ParsedFileResult(ents, data, deletedEntities, deleteRules);
    }

    private void ApplyParsedResults(ParsedFileResult?[] parsed)
    {
        var newEntities = new List<EntityPrototype>();
        var entityPatches = new List<EntityPrototype>();
        var deletedEntities = new List<string>();
        var deleteRules = new List<YamlPatchOps.PrototypeDeleteRule>();

        // 1. Apply data prototypes & data patches in deterministic order
        for (int i = 0; i < parsed.Length; i++)
        {
            var r = parsed[i];
            if (r == null) continue;

            if (r.Entities != null)
            {
                foreach (var bp in r.Entities)
                {
                    if (bp.IsPatch) entityPatches.Add(bp);
                    else newEntities.Add(bp);
                }
            }

            if (r.DeletedEntityIds != null) deletedEntities.AddRange(r.DeletedEntityIds);
            if (r.DeleteRules != null) deleteRules.AddRange(r.DeleteRules);

            if (r.DataDocs != null)
            {
                foreach (var (targetType, id, isPatch, isDelete, rawDoc) in r.DataDocs)
                {
                    if (isDelete)
                    {
                        if (!string.IsNullOrEmpty(id))
                        {
                            _dataPrototypes[targetType].Remove(id);
                            _rawDataPrototypes[targetType].Remove(id);
                            LogInfo($"Deleted Data Prototype [{targetType.Name}]: '{id}'");
                        }
                        continue;
                    }

                    Dictionary<string, object> effectiveRaw;
                    if (isPatch && !string.IsNullOrEmpty(id) && _rawDataPrototypes[targetType].TryGetValue(id, out var existingRaw))
                    {
                        effectiveRaw = YamlPatchOps.DeepMergeStrings(existingRaw, rawDoc, mergeLists: true);
                    }
                    else
                    {
                        effectiveRaw = (Dictionary<string, object>)YamlPatchOps.StripPatchWrappers(rawDoc)!;
                    }

                    try
                    {
                        string yamlText = _serializer.Serialize(effectiveRaw);
                        if (_deserializer.Deserialize(yamlText, targetType) is IPrototype dataProto)
                        {
                            _dataPrototypes[targetType][dataProto.ID] = dataProto;
                            _rawDataPrototypes[targetType][dataProto.ID] = effectiveRaw;
                            LogInfo($"Registered Data Prototype [{targetType.Name}]: '{dataProto.ID}'");
                        }
                    }
                    catch (Exception ex)
                    {
                        LogError($"Failed to deserialize Data Prototype [{targetType.Name}] '{id}': {ex.Message}");
                    }
                }
            }
        }

        // 2. Build new / overridden entity blueprints (resolving single & multi-parent inheritance topologically)
        var byId = new Dictionary<string, EntityPrototype>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in _prototypes.Values) byId[existing.ID] = existing;
        foreach (var b in newEntities) byId[b.ID] = b;

        int Depth(EntityPrototype b, int guard = 0)
        {
            if (guard >= 32) return 32;
            int maxP = 0;
            foreach (var pId in b.EffectiveParents())
            {
                if (byId.TryGetValue(pId, out var p))
                    maxP = Math.Max(maxP, 1 + Depth(p, guard + 1));
            }
            return maxP;
        }

        foreach (var bp in newEntities.OrderBy(b => Depth(b)))
        {
            BuildBlueprint(bp);
            RegisterWeaponComponent(bp);
        }

        // 3. Apply in-place entity patches (`patch: true`) & propagate to children
        foreach (var patch in entityPatches)
        {
            ApplyEntityPatch(patch);
        }

        // 4. Apply single tombstones (`delete: true`) and bulk `prototypeDelete` rules
        foreach (string id in deletedEntities)
            DeleteEntityPrototype(id);

        foreach (var rule in deleteRules)
            ApplyDeleteRule(rule);
    }

    private void ApplyEntityPatch(EntityPrototype patch)
    {
        if (!_prototypes.TryGetValue(patch.ID, out var target))
        {
            // Patch targeting an ID that didn't exist yet falls back to registering it cleanly.
            LogWarning($"Entity patch '{patch.ID}' had no base prototype; registering as new blueprint.");
            BuildBlueprint(patch);
            RegisterWeaponComponent(patch);
            return;
        }

        if (patch.Abstract) target.Abstract = true;
        if (!string.IsNullOrEmpty(patch.Parent)) target.Parent = patch.Parent;
        if (patch.Parents.Count > 0) target.Parents = new List<string>(patch.Parents);

        // Strip removed components from this blueprint (and propagate removal to children that inherited them)
        foreach (string rem in patch.RemovedComponents)
        {
            target.RemovedComponents.Add(rem);
            string? k = target.Components.Keys.FirstOrDefault(c => string.Equals(c, rem, StringComparison.OrdinalIgnoreCase));
            if (k != null)
            {
                var oldDict = target.Components[k];
                target.Components.Remove(k);
                target.Own.Remove(k);
                PropagateRemovalToChildren(target, k, oldDict);
            }
        }

        // Deep-merge patched components into target (preserving untouched fields and applying !Remove/!Index list ops)
        foreach (var (compKey, patchFields) in patch.Components)
        {
            string? existingKey = target.Components.Keys.FirstOrDefault(c => string.Equals(c, compKey, StringComparison.OrdinalIgnoreCase));
            if (existingKey == null)
            {
                var clean = (Dictionary<string, object>)YamlPatchOps.StripPatchWrappers(patchFields)!;
                target.Components[compKey] = clean;
                if (Merges(compKey)) target.Own[compKey] = clean;
                PropagateAdditionToChildren(target, compKey, clean);
            }
            else
            {
                var merged = YamlPatchOps.DeepMergeStrings(target.Components[existingKey], patchFields, mergeLists: true);
                var oldDict = target.Components[existingKey];
                target.Components[existingKey] = merged;
                if (Merges(existingKey)) target.Own[existingKey] = merged;
                PropagateUpdateToChildren(target, existingKey, oldDict, merged);
            }
        }

        RegisterWeaponComponent(target);
        LogInfo($"Patched Entity Prototype Blueprint: '{patch.ID}'");
    }

    private void PropagateRemovalToChildren(EntityPrototype parent, string compKey, Dictionary<string, object> oldDict)
    {
        foreach (var child in _prototypes.Values)
        {
            if (child == parent || !InheritsDirectlyFrom(child, parent.ID)) continue;
            string? ck = child.Components.Keys.FirstOrDefault(c => string.Equals(c, compKey, StringComparison.OrdinalIgnoreCase));
            if (ck != null && ReferenceEquals(child.Components[ck], oldDict))
            {
                child.Components.Remove(ck);
                PropagateRemovalToChildren(child, ck, oldDict);
            }
        }
    }

    private void PropagateAdditionToChildren(EntityPrototype parent, string compKey, Dictionary<string, object> addedDict)
    {
        foreach (var child in _prototypes.Values)
        {
            if (child == parent || !InheritsDirectlyFrom(child, parent.ID)) continue;
            if (child.RemovedComponents.Contains(compKey)) continue;
            bool hasOwn = child.Components.Keys.Any(c => string.Equals(c, compKey, StringComparison.OrdinalIgnoreCase));
            if (!hasOwn)
            {
                child.Components[compKey] = addedDict;
                PropagateAdditionToChildren(child, compKey, addedDict);
            }
        }
    }

    private void PropagateUpdateToChildren(EntityPrototype parent, string compKey, Dictionary<string, object> oldDict, Dictionary<string, object> newDict)
    {
        foreach (var child in _prototypes.Values)
        {
            if (child == parent || !InheritsDirectlyFrom(child, parent.ID)) continue;
            if (child.RemovedComponents.Contains(compKey)) continue;
            string? ck = child.Components.Keys.FirstOrDefault(c => string.Equals(c, compKey, StringComparison.OrdinalIgnoreCase));
            if (ck != null && ReferenceEquals(child.Components[ck], oldDict))
            {
                child.Components[ck] = newDict;
                PropagateUpdateToChildren(child, ck, oldDict, newDict);
            }
            else if (ck != null && child.Own.TryGetValue(ck, out var childOwn))
            {
                var reMerged = YamlPatchOps.DeepMergeStrings(newDict, childOwn, mergeLists: false);
                var prevChild = child.Components[ck];
                child.Components[ck] = reMerged;
                PropagateUpdateToChildren(child, ck, prevChild, reMerged);
            }
        }
    }

    private static bool InheritsDirectlyFrom(EntityPrototype child, string parentId) =>
        child.EffectiveParents().Any(p => string.Equals(p, parentId, StringComparison.OrdinalIgnoreCase));

    private void DeleteEntityPrototype(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        _deletedEntityIds.Add(id);
        if (_prototypes.Remove(id))
            LogInfo($"Deleted Entity Prototype: '{id}'");

        // Also remove any derived CombatWeaponPrototype registered from that weapon entity
        if (_dataPrototypes.TryGetValue(typeof(Prototypes.Combat.CombatWeaponPrototype), out var weapons))
            weapons.Remove(id);
    }

    private void ApplyDeleteRule(YamlPatchOps.PrototypeDeleteRule rule)
    {
        foreach (string id in rule.Ids)
        {
            if (rule.KeepIds.Contains(id)) continue;
            DeleteEntityPrototype(id);
            foreach (var dict in _dataPrototypes.Values)
                dict.Remove(id);
            foreach (var rawDict in _rawDataPrototypes.Values)
                rawDict.Remove(id);
        }

        foreach (var (typeName, ids) in rule.DataIds)
        {
            if (!_prototypeTypes.TryGetValue(typeName, out var targetType)) continue;
            foreach (string id in ids)
            {
                if (rule.KeepIds.Contains(id)) continue;
                _dataPrototypes[targetType].Remove(id);
                _rawDataPrototypes[targetType].Remove(id);
            }
        }

        if (rule.EntityPrefixes.Count > 0)
        {
            var toRemove = _prototypes.Keys
                .Where(k => !rule.KeepIds.Contains(k) &&
                            rule.EntityPrefixes.Any(pref => k.StartsWith(pref, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            foreach (string id in toRemove)
                DeleteEntityPrototype(id);
        }
    }

    private static YamlPatchOps.PrototypeDeleteRule ParseDeleteRule(Dictionary<string, object?> doc)
    {
        var rule = new YamlPatchOps.PrototypeDeleteRule();
        if (doc.TryGetValue("ids", out var idsObj) && idsObj is IList<object?> ids)
            foreach (var x in ids) if (x?.ToString() is { Length: > 0 } s) rule.Ids.Add(s);

        if (doc.TryGetValue("entityPrefixes", out var prefObj) && prefObj is IList<object?> prefs)
            foreach (var x in prefs) if (x?.ToString() is { Length: > 0 } s) rule.EntityPrefixes.Add(s);

        if (doc.TryGetValue("keepIds", out var keepObj) && keepObj is IList<object?> keeps)
            foreach (var x in keeps) if (x?.ToString() is { Length: > 0 } s) rule.KeepIds.Add(s);

        if (doc.TryGetValue("dataIds", out var dataObj) && dataObj is Dictionary<object, object?> dataMap)
        {
            foreach (var (k, v) in dataMap)
            {
                string typeKey = k?.ToString() ?? string.Empty;
                if (string.IsNullOrEmpty(typeKey) || v is not IList<object?> list) continue;
                if (!rule.DataIds.TryGetValue(typeKey, out var bucket))
                    rule.DataIds[typeKey] = bucket = new List<string>();
                foreach (var x in list) if (x?.ToString() is { Length: > 0 } s) bucket.Add(s);
            }
        }
        return rule;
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
        if (bp.Abstract) return;
        var key = bp.Components.Keys.FirstOrDefault(k => string.Equals(k, "CombatWeapon", StringComparison.OrdinalIgnoreCase));
        if (key == null) return;
        try
        {
            var fields = new Dictionary<string, object>();
            foreach (var part in new[] { "CombatWeapon", "MeleeWeapon", "RangedWeapon" })
            {
                var k = bp.Components.Keys.FirstOrDefault(c => string.Equals(c, part, StringComparison.OrdinalIgnoreCase));
                if (k == null) continue;
                foreach (var kv in bp.Components[k])
                    if (kv.Key != "type") fields[kv.Key] = kv.Value;
            }
            if (!fields.ContainsKey("id")) fields["id"] = bp.ID;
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

        var inherited = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
        foreach (string parentId in bp.EffectiveParents())
        {
            if (!_prototypes.TryGetValue(parentId, out EntityPrototype? parentBp)) continue;
            foreach (var (compKey, compVal) in parentBp.Components)
            {
                if (bp.RemovedComponents.Contains(compKey)) continue;
                inherited[compKey] = compVal;
            }
        }

        // Apply inherited components unless stripped by !Remove or replaced/merged by own component
        foreach (var (compKey, compVal) in inherited)
        {
            string? ownKey = bp.Components.Keys.FirstOrDefault(k => string.Equals(k, compKey, StringComparison.OrdinalIgnoreCase));
            if (ownKey == null)
            {
                bp.Components[compKey] = compVal;
            }
            else if (bp.Own.TryGetValue(ownKey, out var own))
            {
                bp.Components[ownKey] = YamlPatchOps.DeepMergeStrings(compVal, own, mergeLists: false);
            }
            else if (HasPatchOps(bp.Components[ownKey]))
            {
                bp.Components[ownKey] = YamlPatchOps.DeepMergeStrings(compVal, bp.Components[ownKey], mergeLists: false);
            }
        }

        // Clean any remaining patch wrappers from own standalone components
        foreach (var k in bp.Components.Keys.ToList())
        {
            if (HasPatchOps(bp.Components[k]))
                bp.Components[k] = (Dictionary<string, object>)YamlPatchOps.StripPatchWrappers(bp.Components[k])!;
        }

        _prototypes[bp.ID] = bp;
        LogInfo($"Cached Entity Prototype Blueprint: '{bp.ID}'");
    }

    private static bool HasPatchOps(Dictionary<string, object> dict)
    {
        foreach (var v in dict.Values)
            if (ContainsPatchOp(v)) return true;
        return false;
    }

    private static bool ContainsPatchOp(object? v) => v switch
    {
        YamlPatchOps.RemovedMarker or YamlPatchOps.ReplaceWrapper or YamlPatchOps.SequenceOp => true,
        System.Collections.IList list => list.Cast<object?>().Any(ContainsPatchOp),
        Dictionary<object, object?> map => map.Values.Any(ContainsPatchOp),
        Dictionary<string, object> smap => smap.Values.Any(ContainsPatchOp),
        _ => false
    };

    private EntityPrototype? ParseBlueprintFromYamlData(Dictionary<string, object?> doc, bool isPatch = false)
    {
        if (!doc.TryGetValue("type", out var typeObj) || !string.Equals(typeObj?.ToString(), "entity", StringComparison.OrdinalIgnoreCase)) return null;
        if (!doc.TryGetValue("id", out var idObj) || idObj == null) return null;

        var bp = new EntityPrototype { ID = idObj.ToString()!, IsPatch = isPatch };

        if (doc.TryGetValue("abstract", out var absObj))
            bp.Abstract = YamlPatchOps.IsTruthy(absObj);

        if (doc.TryGetValue("parent", out var parentObj) && parentObj != null)
            bp.Parent = parentObj.ToString();

        if (doc.TryGetValue("parents", out var parentsObj) && parentsObj is IList<object?> parentsList)
        {
            foreach (var p in parentsList)
                if (p?.ToString() is { Length: > 0 } ps) bp.Parents.Add(ps);
        }

        if (doc.TryGetValue("components", out var compListObj) && compListObj is IList<object?> comps)
        {
            foreach (var compData in comps)
            {
                // `- !Remove ComponentType` or `- !Remove { type: ComponentType }`
                if (compData is YamlPatchOps.SequenceOp { Kind: YamlPatchOps.SequenceOpKind.Remove } remOp)
                {
                    string? removedType = remOp.Value switch
                    {
                        string s => s,
                        Dictionary<object, object?> d => LookupTypeKey(d),
                        _ => null
                    };
                    if (!string.IsNullOrWhiteSpace(removedType))
                        bp.RemovedComponents.Add(removedType);
                    continue;
                }

                if (compData is Dictionary<object, object?> compDict)
                {
                    var cleanDict = new Dictionary<string, object>();
                    bool removeFlag = false;
                    foreach (var (k, v) in compDict)
                    {
                        string ks = k.ToString()!;
                        if (ks.Equals("remove", StringComparison.OrdinalIgnoreCase) && YamlPatchOps.IsTruthy(v))
                        {
                            removeFlag = true;
                            continue;
                        }
                        if (v != null) cleanDict[ks] = v;
                    }
                    if (cleanDict.TryGetValue("type", out var cType) && cType != null)
                    {
                        string cName = cType.ToString()!;
                        if (removeFlag) bp.RemovedComponents.Add(cName);
                        else bp.Components[cName] = cleanDict;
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

    // Back-compat overload for PrototypeManager.Register.cs
    private EntityPrototype? ParseBlueprintFromYamlData(Dictionary<string, object> doc)
    {
        var nullable = doc.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
        return ParseBlueprintFromYamlData(nullable, isPatch: false);
    }

    private static string? LookupTypeKey(Dictionary<object, object?> d)
    {
        foreach (var (k, v) in d)
            if (string.Equals(k?.ToString(), "type", StringComparison.OrdinalIgnoreCase))
                return v?.ToString();
        return null;
    }

    private static string? LookupTypeKeyObj(Dictionary<object, object> d)
    {
        foreach (var (k, v) in d)
            if (string.Equals(k?.ToString(), "type", StringComparison.OrdinalIgnoreCase))
                return v?.ToString();
        return null;
    }

    /// <summary>Ids of all loaded entity prototypes (after parent inheritance &amp; patches were resolved).</summary>
    public IEnumerable<string> EntityPrototypeIds => _prototypes.Keys;

    /// <summary>Ids of non-abstract entity prototypes (safe for spawn menus and game catalogs).</summary>
    public IEnumerable<string> NonAbstractEntityPrototypeIds =>
        _prototypes.Values.Where(p => !p.Abstract).Select(p => p.ID);

    public bool IsAbstract(string id) =>
        _prototypes.TryGetValue(id, out var bp) && bp.Abstract;

    public IReadOnlyCollection<string> DeletedEntityIds => _deletedEntityIds;

    public bool HasEntityPrototype(string id) => _prototypes.ContainsKey(id);

    /// <summary>All loaded data prototypes of type <typeparamref name="T"/>.</summary>
    public IEnumerable<T> EnumeratePrototypes<T>() where T : class, IPrototype =>
        _dataPrototypes.TryGetValue(typeof(T), out var dict) ? dict.Values.Cast<T>() : Enumerable.Empty<T>();

    /// <summary>All registered data prototype types and their raw YAML dictionaries (used by the release baker).</summary>
    public IReadOnlyDictionary<Type, Dictionary<string, Dictionary<string, object>>> RawDataPrototypes => _rawDataPrototypes;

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
