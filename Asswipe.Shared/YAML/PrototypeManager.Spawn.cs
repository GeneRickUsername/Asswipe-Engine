using System.Reflection;
using Arch.Core.Extensions;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;
using YamlDotNet.Serialization;

namespace Asswipe.Shared.YAML;

public sealed partial class PrototypeManager
{
    private void BuildFlecsPrefab(EntityPrototype bp, IDeserializer deserializer, ISerializer serializer)
    {
        if (!string.IsNullOrEmpty(bp.Parent) && _prototypes.TryGetValue(bp.Parent, out EntityPrototype parentBp))
        {
            foreach (var (parentCompKey, parentCompVal) in parentBp.Components)
            {
                if (!bp.Components.ContainsKey(parentCompKey))
                {
                    bp.Components[parentCompKey] = parentCompVal;
                }
            }
        }

        _prototypes[bp.ID] = bp;
        LogInfo($"Cached Entity Prototype Blueprint: '{bp.ID}'");
    }

    public Entity SpawnFromPrototype(ProtoId<EntityPrototype> protoName, Dictionary<Type, Dictionary<string, object>>? componentOverrides = null)
    {
        if (!_prototypes.TryGetValue(protoName.Id, out EntityPrototype bp))
        {
            LogError($"Prototype '{protoName}' does not exist!");
            return Entity.Null;
        }

        var componentsToInstantiate = new List<object>();

        // 1. Instantiate components from blueprint template data via YamlDotNet deserialization
        foreach (var (compTypeName, fieldsData) in bp.Components)
        {
            if (!ComponentRegistry.TryGetType(compTypeName, out Type compType)) continue;

            try
            {
                // Serialize sub-dictionary to YAML and deserialize back into component type.
                // This automatically triggers all registered IYamlTypeConverters (e.g. for Vector3, colors, etc.)
                string componentYaml = _serializer.Serialize(fieldsData);
                object componentInstance = _deserializer.Deserialize(componentYaml, compType);
                if (componentInstance != null)
                {
                    componentsToInstantiate.Add(componentInstance);
                }
            }
            catch (Exception ex)
            {
                LogError($"Failed to instantiate component '{compTypeName}' for prototype '{protoName.Id}': {ex.Message}");
            }
        }

        // 2. Apply runtime component overrides if provided
        if (componentOverrides != null)
        {
            foreach (var (compType, fieldOverrides) in componentOverrides)
            {
                object? targetComp = componentsToInstantiate.FirstOrDefault(c => c.GetType() == compType);
                if (targetComp == null)
                {
                    targetComp = Activator.CreateInstance(compType)!;
                    componentsToInstantiate.Add(targetComp);
                    LogInfo($"Added missing component override '{compType.Name}' to prototype '{protoName.Id}'");
                }

                var fieldMap = compType.GetFields(BindingFlags.Public | BindingFlags.Instance).ToDictionary(f => f.Name.ToLowerInvariant(), f => f);
                foreach (var (rawFieldName, overrideVal) in fieldOverrides)
                {
                    string fieldKey = rawFieldName.ToLowerInvariant();
                    if (overrideVal != null && fieldMap.TryGetValue(fieldKey, out var field))
                    {
                        try
                        {
                            string valYaml = _serializer.Serialize(overrideVal);
                            object? convertedVal = _deserializer.Deserialize(valYaml, field.FieldType);

                            field.SetValue(targetComp, convertedVal);
                        }
                        catch (Exception ex)
                        {
                            LogError($"Failed to apply override for field '{rawFieldName}' on '{compType.Name}': {ex.Message}");
                        }
                    }
                }
            }
        }

        // 3. Create entity in Arch with all components built in a single batch
        Entity entity = _world.Create();
        foreach (var comp in componentsToInstantiate)
            entity.Add(comp);

        // 4. Fire EntitySpawnedEvent via Arch.Bus (using ref)
        var spawnedEvent = new EntitySpawnedEvent(entity);
        EventBus.Send(ref spawnedEvent);

        // 5. Fire ComponentAddedEvent for each instantiated component via Arch.Bus (using ref)
        foreach (var component in componentsToInstantiate)
        {
            var addedEvent = new ComponentAddedEvent(entity, component.GetType());
            EventBus.Send(ref addedEvent);
            var setEvent = new ComponentSetEvent(entity, component.GetType());
            EventBus.Send(ref setEvent);
        }
        return entity;
    }
}