using System.Numerics;
using System.Reflection;
using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Components.IK;
using Asswipe.Shared.Engine;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>
/// Feeds the "EntityProfiler" visualizer: a filtered tree of live entities (scrolls by rows: wheel, or a page with &lt; &gt;) and a table inspector (Field | Type | Value) for the
/// selected one. The tree follows <see cref="ParentComponent"/> / <see cref="ChildrenComponent"/>: root entities
/// (no live parent) come first, and each parent's toggle expands or collapses its children in place. Any row,
/// parent or child, can be selected for the inspector. Every public field is shown; editable ones (numbers, bools, enums, strings, vectors,
/// quaternions) are text fields that write straight back to the component on Enter through
/// <see cref="ComponentEditor"/>. Components can be added by name and removed where that is safe.
///
/// Rows are pooled widgets tagged with <see cref="ListRowComponent"/>: entity rows carry the entity id as Key,
/// inspector rows carry "ComponentFullName|Field" (or the component's full name on a header's remove button).
/// </summary>
public sealed class EntityProfilerSystem : EntitySystem
{
    [Dependency] private UiVisualizerSystem _visualizers = default!;
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public const string VisualizerId = "EntityProfiler";
    private const int PageSize = 20;
    private const int MaxInspectorRows = 18;

    private static readonly Vector4 RowNormal = new(0.09f, 0.09f, 0.10f, 1f);
    private static readonly Vector4 RowSelected = new(0.14f, 0.20f, 0.32f, 1f);
    private static readonly Vector4 ValueEditable = new(0.90f, 0.90f, 0.90f, 1f);
    private static readonly Vector4 ValueReadOnly = new(0.50f, 0.50f, 0.54f, 1f);
    private static readonly Vector4 StripeEven = new(0.06f, 0.06f, 0.065f, 1f);
    private static readonly Vector4 StripeOdd = new(0.085f, 0.085f, 0.095f, 1f);

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -30;

    private static readonly QueryDescription AllEntities = new();

    private Entity _window = Entity.Null;
    private Entity _selected = Entity.Null;
    private bool _hideUi = true;
    /// <summary>First entity row shown (the list scrolls by rows: wheel over it, or a page with &lt; &gt;).</summary>
    private int _first;
    private Entity _inspectorColumns = Entity.Null;
    private int _inspectorScroll;
    private string _status = string.Empty;
    private string _inspectorSignature = "?";
    private float _refreshTimer;

    private readonly List<Entity> _entityRows = new();
    private readonly List<(Entity Entity, int Depth, int ChildCount)> _matches = new();
    private readonly HashSet<Entity> _expanded = new();
    private readonly HashSet<Entity> _visibleSet = new();
    private readonly HashSet<Entity> _revealed = new();
    private const float IndentPerLevel = 12f;
    private readonly List<Entity> _inspectorRows = new();
    private readonly Queue<(string Action, Entity Widget, string Text)> _pending = new();

    public Entity SelectedEntity => _selected;

    public override void Update(float deltaTime)
    {
        if (!_visualizers.TryGetWindow(VisualizerId, out Entity window))
        {
            _window = Entity.Null;
            _entityRows.Clear();
            _inspectorRows.Clear();
            _inspectorSignature = "?";
            _pending.Clear();
            return;
        }

        if (window != _window)
        {
            _window = window;
            _entityRows.Clear();
            _inspectorRows.Clear();
            _inspectorSignature = "?";
            _refreshTimer = 0f;
            ApplyArgument(window.Get<UiVisualizerComponent>().Argument);
        }
        else if (window.Get<UiVisualizerComponent>().Argument is { Length: > 0 } argument)
        {
            ApplyArgument(argument); // re-opened with a new id ('ents 42')
        }

        bool force = false;
        while (_pending.Count > 0)
        {
            var (action, widget, text) = _pending.Dequeue();
            Handle(action, widget, text);
            force = true;
        }

        if (HandleScroll()) force = true;

        _refreshTimer -= deltaTime;
        if (_refreshTimer > 0f && !force) return;
        _refreshTimer = 0.25f;

        RefreshList();
        RefreshInspector();
        SetText(_window, "Status", _status);
    }

    private void ApplyArgument(string argument)
    {
        _window.Get<UiVisualizerComponent>().Argument = string.Empty;
        if (int.TryParse(argument.TrimStart('#'), out int id) && ComponentEditor.TryFindEntity(Core.World, id, out var entity))
            Select(entity);
    }

    private bool TryRowEntity(Entity widget, out Entity entity)
    {
        entity = Entity.Null;
        return widget.IsAlive() && widget.Has<ListRowComponent>() &&
               int.TryParse(widget.Get<ListRowComponent>().Key, out int id) &&
               ComponentEditor.TryFindEntity(Core.World, id, out entity);
    }

    /// <summary>
    /// Selects an entity in the inspector (used by the console's 'ents &lt;id&gt;'), expanding its ancestors so the
    /// row is visible in the tree.
    /// </summary>
    public void Select(Entity entity)
    {
        int guard = 0;
        for (Entity p = ParentOf(entity); p != Entity.Null && guard++ < 256; p = ParentOf(p))
            _expanded.Add(p);
        _selected = entity;
        _inspectorScroll = 0;
        _inspectorSignature = "?";
        _status = entity.IsAlive() ? $"Selected #{entity.Id}" : string.Empty;
    }

    // =========================================================================
    // ACTIONS
    // =========================================================================

    private void Handle(string action, Entity widget, string text)
    {
        switch (action)
        {
            case "entities:toggleui":
                _hideUi = !_hideUi;
                _first = 0;
                SetText(_window, "UiToggle", _hideUi ? "UI: hidden" : "UI: shown");
                break;
            case "entities:prev":
                _first = Math.Max(0, _first - PageSize);
                break;
            case "entities:next":
                _first += PageSize;
                break;
            case "entities:filter":
                _first = 0;
                break;
            case "entities:select":
                if (TryRowEntity(widget, out var entity))
                    Select(entity);
                break;
            case "entities:toggle":
                if (TryRowEntity(widget, out var parent) && !_expanded.Remove(parent))
                    _expanded.Add(parent);
                break;
            case "entities:collapseall":
                _expanded.Clear();
                _first = 0;
                break;
            case "entities:despawn":
                Despawn();
                break;
            case "entities:addcomp":
                AddComponent(text.Trim());
                break;
            case "inspector:mirror-gait":
                GaitInspector.Toggle(_selected, widget);
                break;
            case "inspector:set":
                SetField(widget, text);
                break;
            case "inspector:remove":
                RemoveComponent(widget);
                break;
        }
    }

    private void Despawn()
    {
        if (!_selected.IsAlive()) { _status = "Nothing selected."; return; }
        if (_selected.Has<WidgetComponent>()) { _status = "Widgets are owned by the UI systems; close the window/screen instead."; return; }

        int id = _selected.Id;
        DespawnEntity(_selected);
        Select(Entity.Null);
        _status = $"Despawned #{id}.";
    }

    private void AddComponent(string name)
    {
        if (!_selected.IsAlive()) { _status = "Select an entity first."; return; }
        if (name.Length == 0) return;

        if (!Core.ComponentRegistry.TryGetType(name, out var type))
        {
            _status = $"Unknown component '{name}'.";
            return;
        }

        ComponentEditor.TryAddComponent(Core.World, _selected, type, out _status);
        _inspectorSignature = "?";
    }

    private void RemoveComponent(Entity button)
    {
        if (!_selected.IsAlive() || !button.IsAlive() || !button.Has<ListRowComponent>()) return;

        Type? type = FindComponentType(button.Get<ListRowComponent>().Key);
        if (type == null) { _status = "That component is gone."; return; }

        ComponentEditor.TryRemoveComponent(Core.World, _selected, type, out _status);
        _inspectorSignature = "?";
    }

    private void SetField(Entity field, string text)
    {
        if (!_selected.IsAlive() || !field.IsAlive() || !field.Has<ListRowComponent>()) return;

        string key = field.Get<ListRowComponent>().Key;
        int bar = key.IndexOf('|');
        if (bar < 0) return;

        Type? type = FindComponentType(key[..bar]);
        if (type == null) { _status = "That component is gone."; return; }

        ComponentEditor.TrySetField(_selected, type, key[(bar + 1)..], text, out _status);
        _interaction.Focus(Entity.Null); // let the refresh show the parsed value
    }

    private Type? FindComponentType(string fullName) =>
        _selected.IsAlive()
            ? _selected.GetComponentTypes().Components.ToArray().Select(t => t.Type).FirstOrDefault(t => t.FullName == fullName)
            : null;

    private bool HandleScroll()
    {
        float wheel = Input.ScrollDelta.Y;
        if (wheel == 0f) return false;

        Entity list = Proto.FindWidget(_window, "EntityList");
        if (list.IsAlive() && list.Get<WidgetRectComponent>().Contains(Input.MousePosition))
        {
            int was = _first;
            _first = Math.Max(0, _first - (int)MathF.Round(wheel) * 3);
            return was != _first;
        }

        Entity inspector = Proto.FindWidget(_window, "Inspector");
        if (!inspector.IsAlive() || !inspector.Get<WidgetRectComponent>().Contains(Input.MousePosition)) return false;

        int before = _inspectorScroll;
        _inspectorScroll = Math.Clamp(_inspectorScroll - (int)MathF.Round(wheel) * 3, 0, Math.Max(0, _inspectorRows.Count - MaxInspectorRows));
        return before != _inspectorScroll;
    }

    // =========================================================================
    // ENTITY LIST
    // =========================================================================

    private void RefreshList()
    {
        string filter = GetText(Proto.FindWidget(_window, "Filter")).Trim();

        // 1. Candidate set (UI toggle) and, with a filter, the matches plus every ancestor of a match so the path
        //    to it stays visible and is forced open.
        _visibleSet.Clear();
        _revealed.Clear();
        Core.World.Query(in AllEntities, (Entity entity) =>
        {
            if (_hideUi && IsUiEntity(entity)) return;
            if (filter.Length > 0 && !Matches(entity, filter)) return;
            _visibleSet.Add(entity);
        });

        if (filter.Length > 0)
        {
            foreach (var match in _visibleSet.ToArray())
            {
                int guard = 0;
                for (Entity p = ParentOf(match); p != Entity.Null && guard++ < 256; p = ParentOf(p))
                {
                    if (_hideUi && IsUiEntity(p)) break;
                    _visibleSet.Add(p);
                    _revealed.Add(p);
                }
            }
        }

        // 2. Roots: entities whose parent is missing, dead or filtered out. Sorted by id.
        var roots = new List<Entity>();
        foreach (var entity in _visibleSet)
        {
            Entity parent = ParentOf(entity);
            if (parent == Entity.Null || !_visibleSet.Contains(parent))
                roots.Add(entity);
        }
        roots.Sort((a, b) => a.Id.CompareTo(b.Id));

        // 3. Flatten depth-first; children appear (in ChildrenComponent order) only under expanded parents.
        _matches.Clear();
        var onPath = new HashSet<Entity>();
        foreach (var root in roots)
            AppendTree(root, 0, onPath);

        _expanded.RemoveWhere(e => !e.IsAlive());

        _first = Math.Clamp(_first, 0, Math.Max(0, _matches.Count - PageSize));
        int last = Math.Min(_matches.Count, _first + PageSize);
        SetText(_window, "PageLabel", _matches.Count == 0 ? "no matches" : $"rows {_first + 1}-{last} of {_matches.Count}  ({_visibleSet.Count} entities, {roots.Count} roots)");

        Entity list = Proto.FindWidget(_window, "EntityList");
        if (!list.IsAlive()) return;

        int start = _first;
        int shown = Math.Clamp(_matches.Count - start, 0, PageSize);

        while (_entityRows.Count < shown)
        {
            Entity row = Proto.SpawnWidget("EntityRow", parent: list);
            if (row == Entity.Null) break;
            _entityRows.Add(row);
        }

        for (int i = 0; i < _entityRows.Count; i++)
        {
            Entity row = _entityRows[i];
            if (!row.IsAlive()) continue;

            bool used = i < shown;
            row.Get<WidgetComponent>().Visible = used;
            if (!used) continue;

            var (entity, depth, childCount) = _matches[start + i];
            ref var listRow = ref row.Get<ListRowComponent>();
            listRow.Index = start + i;
            listRow.Key = entity.Id.ToString();
            listRow.Selected = entity == _selected;

            float indent = depth * IndentPerLevel;
            row.Get<WidgetStateColorsComponent>().Normal = listRow.Selected ? RowSelected : RowNormal;
            ref var text = ref row.Get<WidgetTextComponent>();
            text.Text = $"#{entity.Id,-5} {Describe(entity)}{(childCount > 0 ? $"  ({childCount})" : "")}";
            text.Padding = text.Padding with { X = 26f + indent };

            Entity toggle = Proto.FindWidget(row, "Toggle");
            if (toggle.IsAlive())
            {
                toggle.Get<WidgetComponent>().Visible = childCount > 0;
                toggle.Get<ListRowComponent>().Key = listRow.Key;
                toggle.Get<WidgetRectComponent>().Position = new Vector2(4f + indent, 0f);
                toggle.Get<WidgetTextComponent>().Text = IsOpen(entity) ? "-" : "+";
            }
        }
    }

    private bool IsOpen(Entity entity) => _expanded.Contains(entity) || _revealed.Contains(entity);

    private void AppendTree(Entity entity, int depth, HashSet<Entity> onPath)
    {
        if (!onPath.Add(entity)) return; // cycle guard

        var children = VisibleChildren(entity);
        _matches.Add((entity, depth, children.Count));

        if (children.Count > 0 && IsOpen(entity) && depth < 64)
        {
            foreach (var child in children)
                AppendTree(child, depth + 1, onPath);
        }

        onPath.Remove(entity);
    }

    private List<Entity> VisibleChildren(Entity entity)
    {
        var result = new List<Entity>();
        if (!entity.Has<ChildrenComponent>()) return result;

        var children = entity.Get<ChildrenComponent>().Entities;
        if (children == null) return result;

        foreach (var child in children)
        {
            // Only children that really point back at this parent (stale lists are ignored).
            if (child.IsAlive() && _visibleSet.Contains(child) && ParentOf(child) == entity)
                result.Add(child);
        }
        return result;
    }

    private static Entity ParentOf(Entity entity)
    {
        if (entity == Entity.Null || !entity.IsAlive() || !entity.Has<ParentComponent>()) return Entity.Null;
        Entity parent = entity.Get<ParentComponent>().Parent;
        return parent != entity && parent != Entity.Null && parent.IsAlive() ? parent : Entity.Null;
    }

    private static bool IsUiEntity(Entity entity) => entity.Has<WidgetComponent>() || entity.Has<UiRequestComponent>();

    private static bool Matches(Entity entity, string filter)
    {
        if (filter.StartsWith('#'))
            return entity.Id.ToString() == filter[1..];
        if (int.TryParse(filter, out int id))
            return entity.Id == id;

        if (entity.Has<WidgetComponent>())
        {
            var node = entity.Get<WidgetComponent>();
            if (node.PrototypeId.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                node.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        foreach (var type in entity.GetComponentTypes())
        {
            if (type.Type.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static string Describe(Entity entity)
    {
        if (entity.Has<WidgetComponent>())
        {
            var node = entity.Get<WidgetComponent>();
            string proto = node.PrototypeId.Length > 0 ? node.PrototypeId : "inline";
            return node.Name.Length > 0 ? $"widget {proto}/{node.Name}" : $"widget {proto}";
        }

        var names = entity.GetComponentTypes().Components.ToArray().Select(t => ComponentEditor.ShortName(t.Type)).OrderBy(n => n);
        string joined = string.Join(", ", names);
        if (entity.Has<BoneComponent>() && entity.Get<BoneComponent>().BoneName is { Length: > 0 } bone)
            joined = $"bone {bone}";
        return joined.Length > 40 ? joined[..39] + "…" : joined;
    }

    // =========================================================================
    // INSPECTOR
    // =========================================================================

    private void RefreshInspector()
    {
        Entity inspector = Proto.FindWidget(_window, "Inspector");
        if (!inspector.IsAlive()) return;

        if (_selected != Entity.Null && !_selected.IsAlive())
        {
            _status = "Selected entity was destroyed.";
            _selected = Entity.Null;
        }

        object[] components = _selected.IsAlive() ? ComponentEditor.GetComponents(_selected) : Array.Empty<object>();
        Array.Sort(components, (a, b) => string.Compare(a.GetType().Name, b.GetType().Name, StringComparison.Ordinal));

        string signature = _selected.IsAlive()
            ? $"{_selected.Id}:{_selected.Version}:" + string.Join(',', components.Select(c => c.GetType().FullName))
            : string.Empty;

        if (signature != _inspectorSignature)
        {
            RebuildInspector(inspector, components);
            _inspectorSignature = signature;
        }

        UpdateInspectorValues(components);
        ApplyInspectorScroll();
    }

    private void RebuildInspector(Entity inspector, object[] components)
    {
        foreach (var row in _inspectorRows)
            Proto.DespawnWidget(row);
        _inspectorRows.Clear();
        if (_inspectorColumns.IsAlive()) Proto.DespawnWidget(_inspectorColumns);
        _inspectorColumns = Entity.Null;

        // Focus may have pointed at a field we just destroyed.
        if (_interaction.FocusedWidget != Entity.Null && !_interaction.FocusedWidget.IsAlive())
            _interaction.Focus(Entity.Null);

        if (!_selected.IsAlive())
        {
            Entity hint = Proto.SpawnWidget("DimMonoLabel", parent: inspector);
            SetOwnText(hint, "Select an entity on the left.");
            _inspectorRows.Add(hint);
            return;
        }

        // Column headings stay put while the rows below them scroll.
        _inspectorColumns = Proto.SpawnWidget("InspectorColumns", parent: inspector);
        int stripe = 0;

        foreach (var component in components)
        {
            Type type = component.GetType();
            stripe = 0;

            Entity header = Proto.SpawnWidget("InspectorHeader", parent: inspector);
            SetText(header, "Name", ComponentEditor.ShortName(type));
            Entity remove = Proto.FindWidget(header, "RemoveButton");
            if (remove.IsAlive()) remove.Get<ListRowComponent>().Key = type.FullName ?? type.Name;
            _inspectorRows.Add(header);

            if (component is ProceduralLocomotionComponent locomotion)
                GaitInspector.AddRows(Proto, inspector, _inspectorRows, locomotion);

            foreach (var field in ComponentEditor.GetFields(type))
            {
                Entity row = Proto.SpawnWidget("InspectorField", parent: inspector);
                SetText(row, "FieldName", field.Name);
                SetText(row, "FieldType", TypeName(field.Type));
                if (row.Has<WidgetPanelComponent>()) row.Get<WidgetPanelComponent>().Color = stripe++ % 2 == 0 ? StripeEven : StripeOdd;

                Entity value = Proto.FindWidget(row, "Value");
                if (value.IsAlive())
                {
                    value.Get<ListRowComponent>().Key = $"{type.FullName}|{field.Name}";
                    bool editable = ComponentEditor.IsEditable(field.Type) && !field.ReadOnly;
                    value.Get<WidgetInteractableComponent>().Enabled = editable;
                    value.Get<WidgetTextComponent>().Color = editable ? ValueEditable : ValueReadOnly;
                }

                _inspectorRows.Add(row);
            }
        }
    }

    private void UpdateInspectorValues(object[] components)
    {
        if (components.Length == 0) return;

        var byName = components.ToDictionary(c => c.GetType().FullName ?? c.GetType().Name);
        Entity focused = _interaction.FocusedWidget;

        foreach (var row in _inspectorRows)
        {
            if (row.IsAlive() && row.Has<ListRowComponent>() && GaitInspector.Refresh(_selected, row)) continue;
            Entity value = row.IsAlive() ? Proto.FindWidget(row, "Value") : Entity.Null;
            if (!value.IsAlive() || value == focused) continue; // never overwrite what the user is typing

            string key = value.Get<ListRowComponent>().Key;
            int bar = key.IndexOf('|');
            if (bar < 0 || !byName.TryGetValue(key[..bar], out var component)) continue;

            var field = ComponentEditor.GetFields(component.GetType()).FirstOrDefault(f => f.Name == key[(bar + 1)..]);
            if (field != null)
                value.Get<WidgetTextComponent>().Text = ComponentEditor.Format(field.GetValue(component));
        }
    }

    private void ApplyInspectorScroll()
    {
        _inspectorScroll = Math.Clamp(_inspectorScroll, 0, Math.Max(0, _inspectorRows.Count - MaxInspectorRows));
        for (int i = 0; i < _inspectorRows.Count; i++)
        {
            if (_inspectorRows[i].IsAlive())
                _inspectorRows[i].Get<WidgetComponent>().Visible = i >= _inspectorScroll;
        }
    }

    // =========================================================================
    // EVENTS / HELPERS
    // =========================================================================

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action.StartsWith("entities:", StringComparison.Ordinal) || ev.Action.StartsWith("inspector:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, string.Empty));
    }

    [Event]
    public void OnTextSubmitted(ref WidgetTextSubmittedEvent ev)
    {
        if (ev.Action.StartsWith("entities:", StringComparison.Ordinal) || ev.Action.StartsWith("inspector:", StringComparison.Ordinal))
            _pending.Enqueue((ev.Action, ev.Widget, ev.Text));
    }

    /// <summary>Short C#-style name of a field type for the inspector's Type column (float, Vector3, List&lt;Entity&gt;...).</summary>
    public static string TypeName(Type t)
    {
        if (Nullable.GetUnderlyingType(t) is { } inner) return TypeName(inner) + "?";
        if (t.IsArray) return TypeName(t.GetElementType()!) + "[]";
        if (t.IsGenericType)
        {
            string name = t.Name;
            int tick = name.IndexOf('`');
            if (tick > 0) name = name[..tick];
            return name + "<" + string.Join(", ", t.GetGenericArguments().Select(TypeName)) + ">";
        }
        return t == typeof(float) ? "float" : t == typeof(double) ? "double" : t == typeof(int) ? "int" : t == typeof(uint) ? "uint"
            : t == typeof(bool) ? "bool" : t == typeof(string) ? "string" : t == typeof(byte) ? "byte" : t == typeof(long) ? "long"
            : t == typeof(short) ? "short" : t.Name;
    }

    private static string GetText(Entity widget) =>
        widget.IsAlive() && widget.Has<WidgetTextComponent>() ? widget.Get<WidgetTextComponent>().Text ?? string.Empty : string.Empty;

    private void SetText(Entity parent, string name, string text) => SetOwnText(Proto.FindWidget(parent, name), text);

    private static void SetOwnText(Entity widget, string text)
    {
        if (widget != Entity.Null && widget.IsAlive() && widget.Has<WidgetTextComponent>())
            widget.Get<WidgetTextComponent>().Text = text;
    }
}
