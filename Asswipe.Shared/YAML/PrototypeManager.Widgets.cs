using Arch.Core.Extensions;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.UI;

namespace Asswipe.Shared.YAML;

/// <summary>
/// WidgetPrototype instantiation: every widget node becomes an Arch entity whose components are built
/// from YAML through the same ComponentRegistry path as entity prototypes. Hierarchy is stored in
/// <see cref="WidgetComponent"/> (Parent/Children) and roots are tagged with <see cref="WidgetRootComponent"/>.
/// </summary>
public sealed partial class PrototypeManager
{
    private const int MaxWidgetInheritanceDepth = 16;

    /// <summary>
    /// Spawns a widget tree. With no <paramref name="parent"/> the widget becomes a root on <paramref name="layer"/>.
    /// </summary>
    public Entity SpawnWidget(ProtoId<WidgetPrototype> protoId, Entity parent = default, int layer = 0)
    {
        if (protoId.Id == null || TryIndex<WidgetPrototype>(protoId.Id) is not { } proto)
        {
            LogError($"Widget prototype '{protoId}' does not exist!");
            return Entity.Null;
        }

        var components = ResolveWidgetComponents(proto, out var children);
        return SpawnWidgetNode(proto.ID, name: null, components, children, parent, layer);
    }

    /// <summary>Destroys a widget and its whole subtree, unlinking it from its parent.</summary>
    public void DespawnWidget(Entity widget)
    {
        if (!_world.IsAlive(widget)) return;

        if (widget.Has<WidgetComponent>())
        {
            ref var node = ref widget.Get<WidgetComponent>();

            if (_world.IsAlive(node.Parent) && node.Parent.Has<WidgetComponent>())
                node.Parent.Get<WidgetComponent>().Children.Remove(widget);

            foreach (var child in node.Children.ToArray())
            {
                // Clear the back-link first so the child does not mutate the list we are iterating.
                if (_world.IsAlive(child) && child.Has<WidgetComponent>())
                    child.Get<WidgetComponent>().Parent = Entity.Null;

                DespawnWidget(child);
            }
        }

        var ev = new EntityBeforeDeletedEvent(widget);
        EventBus.Send(ref ev);
        _world.Destroy(widget);
    }

    /// <summary>Depth-first search for a descendant (or the widget itself) by WidgetComponent.Name.</summary>
    public Entity FindWidget(Entity widget, string name)
    {
        if (!_world.IsAlive(widget) || !widget.Has<WidgetComponent>()) return Entity.Null;

        ref var node = ref widget.Get<WidgetComponent>();
        if (string.Equals(node.Name, name, StringComparison.Ordinal)) return widget;

        foreach (var child in node.Children)
        {
            var found = FindWidget(child, name);
            if (found != Entity.Null) return found;
        }

        return Entity.Null;
    }

    private Entity SpawnWidgetNode(
        string prototypeId,
        string? name,
        Dictionary<string, Dictionary<string, object>> componentData,
        List<WidgetChildEntry> children,
        Entity parent,
        int layer)
    {
        string context = $"widget '{prototypeId}'" + (name != null ? $" ({name})" : string.Empty);

        var components = new List<object>(componentData.Count + 2);
        WidgetComponent node = new();
        bool hasRect = false;
        bool hasRoot = false;

        foreach (var (typeName, fields) in componentData)
        {
            if (!TryCreateComponent(typeName, fields, context, out object? component)) continue;

            switch (component)
            {
                case WidgetComponent declaredNode:
                    // Allow YAML to set Name/Visible on the node itself; hierarchy is filled in below.
                    node = declaredNode;
                    node.Children ??= new List<Entity>();
                    continue;
                case WidgetRectComponent:
                    hasRect = true;
                    break;
                case WidgetRootComponent:
                    hasRoot = true;
                    break;
            }

            components.Add(component!);
        }

        bool isRoot = parent == Entity.Null || !_world.IsAlive(parent) || !parent.Has<WidgetComponent>();

        node.PrototypeId = prototypeId;
        if (!string.IsNullOrEmpty(name)) node.Name = name;
        node.Parent = isRoot ? Entity.Null : parent;
        node.Depth = isRoot ? 0 : parent.Get<WidgetComponent>().Depth + 1;
        node.Children = new List<Entity>();
        components.Add(node);

        if (!hasRect)
            components.Add(new WidgetRectComponent());

        if (isRoot && !hasRoot)
            components.Add(new WidgetRootComponent { Layer = layer });

        Entity entity = CreateEntityWithComponents(components);

        if (!isRoot)
            parent.Get<WidgetComponent>().Children.Add(entity);

        foreach (var childEntry in children)
            SpawnWidgetChild(childEntry, entity, prototypeId);

        return entity;
    }

    private void SpawnWidgetChild(WidgetChildEntry entry, Entity parent, string ownerId)
    {
        Dictionary<string, Dictionary<string, object>> components;
        List<WidgetChildEntry> children;
        string prototypeId = string.Empty;

        if (!string.IsNullOrEmpty(entry.Widget))
        {
            if (TryIndex<WidgetPrototype>(entry.Widget) is not { } referenced)
            {
                LogError($"Widget '{ownerId}' references unknown widget prototype '{entry.Widget}'.");
                return;
            }

            prototypeId = referenced.ID;
            components = ResolveWidgetComponents(referenced, out var inheritedChildren);
            children = new List<WidgetChildEntry>(inheritedChildren);
        }
        else
        {
            components = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            children = new List<WidgetChildEntry>();
        }

        MergeWidgetComponents(components, entry.Components, ownerId);
        children.AddRange(entry.Children);

        SpawnWidgetNode(prototypeId, entry.Name, components, children, parent, layer: 0);
    }

    /// <summary>
    /// Flattens a widget prototype's parent chain: parent components first, child fields override
    /// per field; parent children come before the prototype's own children.
    /// </summary>
    private Dictionary<string, Dictionary<string, object>> ResolveWidgetComponents(WidgetPrototype proto, out List<WidgetChildEntry> children)
    {
        var chain = new List<WidgetPrototype>();
        var current = proto;

        while (current != null && chain.Count < MaxWidgetInheritanceDepth)
        {
            if (chain.Contains(current))
            {
                LogError($"Widget prototype '{proto.ID}' has a cyclic parent chain.");
                break;
            }

            chain.Add(current);

            if (string.IsNullOrEmpty(current.Parent)) break;

            var parentProto = TryIndex<WidgetPrototype>(current.Parent);
            if (parentProto == null)
                LogError($"Widget prototype '{current.ID}' has unknown parent '{current.Parent}'.");

            current = parentProto!;
        }

        var components = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
        children = new List<WidgetChildEntry>();

        for (int i = chain.Count - 1; i >= 0; i--)
        {
            MergeWidgetComponents(components, chain[i].Components, chain[i].ID);
            children.AddRange(chain[i].Children);
        }

        return components;
    }

    private void MergeWidgetComponents(
        Dictionary<string, Dictionary<string, object>> target,
        List<Dictionary<string, object>> source,
        string context)
    {
        foreach (var entry in source)
        {
            if (!entry.TryGetValue("type", out var typeObj) || typeObj?.ToString() is not { Length: > 0 } typeName)
            {
                LogWarning($"Widget '{context}' has a component entry without a 'type'. Skipping.");
                continue;
            }

            if (!target.TryGetValue(typeName, out var fields))
            {
                fields = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                target[typeName] = fields;
            }

            foreach (var (key, value) in entry)
                fields[key] = value;
        }
    }
}
