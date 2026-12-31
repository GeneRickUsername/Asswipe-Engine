using System.Numerics;
using System.Reflection;
using Arch.Core.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Maps;
using Asswipe.Shared.Prototypes;
using Silk.NET.Maths;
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

    public Entity SpawnFromPrototype(ProtoId<EntityPrototype> protoName, Dictionary<Type, Dictionary<string, object>>? componentOverrides = null, Vector3D<double> origin = default, Quaternion? turn = null)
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
            if (TryCreateComponent(compTypeName, fieldsData, protoName.Id ?? string.Empty, out object? componentInstance, logUnknownType: false))
                componentsToInstantiate.Add(componentInstance!);
        }

        // 2. Apply runtime component overrides if provided
        ApplyOverrides(componentsToInstantiate, componentOverrides, protoName.Id ?? string.Empty);
        Move(componentsToInstantiate, origin, turn);

        componentsToInstantiate.RemoveAll(c => c is SpawnedFromComponent);
        componentsToInstantiate.Add(new SpawnedFromComponent { Prototype = protoName.Id ?? string.Empty });

        // 3. Create entity in Arch with all components and fire spawn/component events
        return CreateEntityWithComponents(componentsToInstantiate);
    }

    /// <summary>
    /// Spawns one map entity: its prototype with the map's overrides, or, with no prototype, just the components the map
    /// lists. <see cref="Entity.Null"/> when the prototype doesn't exist.
    /// </summary>
    /// <param name="origin">Where the map's own origin is in the world.</param>
    /// <param name="turn">From the map's axes to the world's.</param>
    public Entity SpawnMapEntity(MapEntity entry, Vector3D<double> origin = default, Quaternion? turn = null)
    {
        var overrides = new Dictionary<Type, Dictionary<string, object>>();
        foreach (var component in entry.Components)
        {
            if (!component.TryGetValue("type", out var type) || type is not string name) continue;
            if (!ComponentRegistry.TryGetType(name, out Type compType)) { LogWarning($"Map entity {entry.Uid}: unknown component '{name}'."); continue; }
            overrides[compType] = component.Where(f => f.Key != "type" && f.Value != null).ToDictionary(f => f.Key, f => f.Value);
        }

        if (entry.Proto.Length > 0) return SpawnFromPrototype(entry.Proto, overrides, origin, turn);

        var components = new List<object>();
        ApplyOverrides(components, overrides, string.Empty);
        Move(components, origin, turn);
        return CreateEntityWithComponents(components);
    }

    /// <summary>Places are relative to the origin of their map. Done before anything can ask where the entity is.</summary>
    private static void Move(List<object> components, Vector3D<double> origin, Quaternion? turn)
    {
        if (origin == default && turn == null || components.FindIndex(c => c is TransformComponent) is var i && i < 0) return;
        var transform = (TransformComponent)components[i];
        if (turn is { } turned)
        {
            transform.Position = Vector3D.Transform(transform.Position, new Quaternion<double>(turned.X, turned.Y, turned.Z, turned.W));
            transform.Rotation = Quaternion.Normalize(turned * transform.Rotation);
        }
        transform.Position += origin;
        components[i] = transform;
    }

    private void ApplyOverrides(List<object> components, Dictionary<Type, Dictionary<string, object>>? componentOverrides, string protoName)
    {
        if (componentOverrides == null) return;
        foreach (var (compType, fieldOverrides) in componentOverrides)
        {
            object? targetComp = components.FirstOrDefault(c => c.GetType() == compType);
            if (targetComp == null)
            {
                targetComp = Activator.CreateInstance(compType)!;
                components.Add(targetComp);
                if (protoName.Length > 0) LogInfo($"Added missing component override '{compType.Name}' to prototype '{protoName}'");
            }

            var fieldMap = ComponentMember.Of(compType).ToDictionary(f => f.Name.ToLowerInvariant(), f => f);
            foreach (var (rawFieldName, overrideVal) in fieldOverrides)
            {
                if (overrideVal == null || !fieldMap.TryGetValue(rawFieldName.ToLowerInvariant(), out var field)) continue;
                try
                {
                    string valYaml = _serializer.Serialize(overrideVal);
                    field.SetValue(targetComp, _deserializer.Deserialize(valYaml, field.Type));
                }
                catch (Exception ex)
                {
                    LogError($"Failed to apply override for field '{rawFieldName}' on '{compType.Name}': {ex.Message}");
                }
            }
        }
    }

    /// <summary>
    /// Builds a component instance from YAML field data using the ComponentRegistry shorthand name
    /// (type name without the "Component" suffix). Shared by entity and widget prototypes.
    /// </summary>
    public bool TryCreateComponent(string compTypeName, Dictionary<string, object> fieldsData, string context, out object? component, bool logUnknownType = true)
    {
        component = null;

        if (!ComponentRegistry.TryGetType(compTypeName, out Type compType))
        {
            if (logUnknownType)
                LogWarning($"Unknown component type '{compTypeName}' in '{context}'.");
            return false;
        }

        try
        {
            // Serialize sub-dictionary to YAML and deserialize back into component type.
            // This automatically triggers all registered IYamlTypeConverters (e.g. for Vector3, colors, etc.)
            string componentYaml = _serializer.Serialize(fieldsData);
            component = _deserializer.Deserialize(componentYaml, compType) ?? Activator.CreateInstance(compType);
            return component != null;
        }
        catch (Exception ex)
        {
            LogError($"Failed to instantiate component '{compTypeName}' for prototype '{context}': {ex.Message}");
            return false;
        }
    }

    /// <summary>Creates an Arch entity from boxed components and fires EntitySpawned/ComponentAdded/ComponentSet events.</summary>
    private Entity CreateEntityWithComponents(List<object> components)
    {
        Entity entity = _world.Create();
        foreach (var comp in components)
            entity.Add(comp);

        var spawnedEvent = new EntitySpawnedEvent(entity);
        EventBus.Send(ref spawnedEvent);

        foreach (var component in components)
        {
            var addedEvent = new ComponentAddedEvent(entity, component.GetType());
            EventBus.Send(ref addedEvent);
            var setEvent = new ComponentSetEvent(entity, component.GetType());
            EventBus.Send(ref setEvent);
        }

        return entity;
    }
}