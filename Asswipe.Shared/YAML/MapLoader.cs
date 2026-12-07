using Arch.Core;
using Asswipe.Shared.Engine;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Shared.YAML;

public class MapLoader : EngineClass
{
    protected readonly World _world;
    protected readonly PrototypeManager _prototypeManager;
    protected readonly IDeserializer _deserializer;
    protected readonly ISerializer _serializer;

    public MapLoader(World world, PrototypeManager prototypeManager)
    {
        _world = world;
        _prototypeManager = prototypeManager;

        var builder = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties();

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
    /// Virtual method to allow server-side subclasses to intercept or post-process loaded map entities.
    /// </summary>
    public virtual Dictionary<int, Entity> LoadMapFromYaml(string mapYamlContent)
    {
        var mapFile = _deserializer.Deserialize<MapFile>(mapYamlContent);
        return LoadGroups(mapFile?.Entities);
    }

    /// <summary>Spawns format-1 entity groups (also the <c>entities:</c> section of a format-2 map).</summary>
    public Dictionary<int, Entity> LoadGroups(List<EntityGroup>? groups)
    {
        var spawnedUidToEntityMap = new Dictionary<int, Entity>();

        if (groups == null) return spawnedUidToEntityMap;

        foreach (var group in groups)
        {
            string protoName = group.Proto;

            foreach (var entry in group.Entities)
            {
                var componentOverrides = ParseComponentOverrides(entry.Components);

                Entity spawnedEntity;
                if (string.IsNullOrEmpty(protoName))
                {
                    spawnedEntity = _world.Create();
                }
                else
                {
                    spawnedEntity = _prototypeManager.SpawnFromPrototype(protoName, componentOverrides);
                }

                if (spawnedEntity != default)
                {
                    spawnedUidToEntityMap[entry.Uid] = spawnedEntity;

                    // Virtual hook for child classes to handle individual entity post-processing
                    OnEntityLoaded(entry.Uid, spawnedEntity, entry.Components, protoName);

                    // 4. Fire EntitySpawnedEvent via Arch.Bus (using ref)
                    var spawnedEvent = new EntitySpawnedEvent(spawnedEntity);
                    EventBus.Send(ref spawnedEvent);

                    // 5. Fire ComponentAddedEvent for each instantiated component via Arch.Bus (using ref)
                    foreach (var component in entry.Components)
                    {
                        var addedEvent = new ComponentAddedEvent(spawnedEntity, component.GetType());
                        EventBus.Send(ref addedEvent);
                        var setEvent = new ComponentSetEvent(spawnedEntity, component.GetType());
                        EventBus.Send(ref setEvent);
                    }
                }
            }
        }

        LogInfo($"Successfully spawned Map containing {spawnedUidToEntityMap.Count} entities.");
        return spawnedUidToEntityMap;
    }

    /// <summary>
    /// Extension hook called immediately after an entity from the map is successfully spawned.
    /// </summary>
    protected virtual void OnEntityLoaded(int mapUid, Entity entity, List<Dictionary<string, object>> rawComponents, string protoName)
    {
        // Base implementation does nothing. Overridden on the server.
    }

    public Dictionary<Type, Dictionary<string, object>> ParseComponentOverrides(List<Dictionary<string, object>> rawComponents)
    {
        // ... (keep your existing ParseComponentOverrides logic here)
        var overrides = new Dictionary<Type, Dictionary<string, object>>();
        foreach (var compDict in rawComponents ?? new List<Dictionary<string, object>>())
        {
            if (!compDict.TryGetValue("type", out var typeObj) || typeObj is not string typeName)
                continue;

            if (!_prototypeManager.ComponentRegistry.TryGetType(typeName, out Type compType))
                continue;

            var compOverride = new Dictionary<string, object>();
            foreach (var (rawKey, rawVal) in compDict)
            {
                if (rawKey == "type" || rawVal == null) continue;
                compOverride[rawKey] = rawVal;
            }
            overrides[compType] = compOverride;
        }
        return overrides;
    }
}