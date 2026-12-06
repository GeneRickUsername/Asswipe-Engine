using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes.UI;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.UI.DevTools;

/// <summary>
/// Opens and closes debug visualizer windows (FrameGraph, SystemProfiler, EntityProfiler). A window is a widget
/// root with <see cref="UiVisualizerComponent"/>; its prototype id is the visualizer id. Requests arrive as
/// <see cref="UiRequestComponent"/> entities (console commands, menu buttons) or as click actions:
/// <c>visualizer:toggle:&lt;Id&gt;</c> and <c>visualizer:close</c> (closes the window containing the button).
/// The per-window view systems look their window up here every frame and stop as soon as it is gone.
/// </summary>
public sealed class UiVisualizerSystem : EntitySystem
{
    [Dependency] private WidgetInteractionSystem _interaction = default!;

    public const int BaseLayer = 500;

    public override ExecutionPhase Phase => ExecutionPhase.Main;
    public override int Order => -45;

    private static readonly QueryDescription VisualizerQuery = new QueryDescription().WithAll<UiVisualizerComponent, WidgetComponent>();

    private readonly List<UiRequestComponent> _requests = new();
    private readonly Dictionary<string, Entity> _open = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Entity> _pendingClose = new();
    private int _nextLayer = BaseLayer;

    public IReadOnlyDictionary<string, Entity> OpenWindows => _open;

    public override void Update(float deltaTime)
    {
        RebuildIndex();

        if (Input.IsKeyPressedRaw(Key.F3) && !Input.IsKeyboardCapturedByUi)
            UiRequests.ToggleVisualizer(Core.World, "FrameGraph");

        foreach (var root in _pendingClose)
            Close(root);
        _pendingClose.Clear();

        UiRequests.Drain(Core.World,
            kind => kind is UiRequestKind.ToggleVisualizer or UiRequestKind.OpenVisualizer or UiRequestKind.CloseVisualizer,
            _requests);

        foreach (var request in _requests)
        {
            bool isOpen = TryGetWindow(request.Target, out Entity window);

            switch (request.Kind)
            {
                case UiRequestKind.ToggleVisualizer when isOpen:
                case UiRequestKind.CloseVisualizer when isOpen:
                    Close(window);
                    break;
                case UiRequestKind.ToggleVisualizer:
                case UiRequestKind.OpenVisualizer:
                    if (isOpen) SetArgument(window, request.Argument);
                    else Open(request.Target, request.Argument);
                    break;
            }
        }
    }

    public bool IsOpen(string id) => TryGetWindow(id, out _);

    public bool TryGetWindow(string id, out Entity window)
    {
        if (_open.TryGetValue(id, out window) && window.IsAlive())
            return true;

        window = Entity.Null;
        return false;
    }

    private Entity Open(string id, string argument)
    {
        if (Proto.TryIndex<WidgetPrototype>(id) == null)
        {
            LogError($"Unknown visualizer '{id}' (no WidgetPrototype with that id).");
            return Entity.Null;
        }

        Entity root = Proto.SpawnWidget(id, layer: _nextLayer++);
        if (root == Entity.Null) return Entity.Null;

        var visualizer = root.Has<UiVisualizerComponent>() ? root.Get<UiVisualizerComponent>() : new UiVisualizerComponent();
        visualizer.VisualizerId = id;
        visualizer.Argument = argument ?? string.Empty;
        if (root.Has<UiVisualizerComponent>()) root.Set(visualizer);
        else root.Add(visualizer);

        Entity title = Proto.FindWidget(root, "Title");
        if (title.IsAlive() && title.Has<WidgetTextComponent>() && !string.IsNullOrEmpty(visualizer.Title))
            title.Get<WidgetTextComponent>().Text = visualizer.Title;

        _open[id] = root;
        return root;
    }

    private static void SetArgument(Entity window, string argument)
    {
        if (string.IsNullOrEmpty(argument)) return;
        window.Get<UiVisualizerComponent>().Argument = argument;
    }

    private void Close(Entity root)
    {
        if (!root.IsAlive()) return;

        string id = root.Has<UiVisualizerComponent>() ? root.Get<UiVisualizerComponent>().VisualizerId : string.Empty;

        // Drop focus/press first if it points into this window.
        if (RootOf(_interaction.FocusedWidget) == root || RootOf(_interaction.HoveredWidget) == root)
            _interaction.ResetState();

        Proto.DespawnWidget(root);
        _open.Remove(id);
    }

    private static Entity RootOf(Entity widget) =>
        widget != Entity.Null && widget.IsAlive() ? WidgetTree.GetRoot(widget) : Entity.Null;

    private void RebuildIndex()
    {
        _open.Clear();
        int topLayer = BaseLayer;

        Core.World.Query(in VisualizerQuery, (Entity entity, ref UiVisualizerComponent visualizer) =>
        {
            _open[visualizer.VisualizerId] = entity;
            if (entity.Has<WidgetRootComponent>())
                topLayer = Math.Max(topLayer, entity.Get<WidgetRootComponent>().Layer + 1);
        });

        _nextLayer = Math.Max(_nextLayer, topLayer);
    }

    [Event]
    public void OnWidgetClicked(ref WidgetClickedEvent ev)
    {
        if (ev.Action == "visualizer:close")
        {
            Entity root = WidgetTree.GetRoot(ev.Widget);
            if (root.IsAlive() && root.Has<UiVisualizerComponent>())
                _pendingClose.Add(root);
        }
        else if (ev.Action.StartsWith("visualizer:toggle:", StringComparison.Ordinal))
        {
            UiRequests.ToggleVisualizer(Core.World, ev.Action["visualizer:toggle:".Length..]);
        }
        else if (ev.Widget.IsAlive())
        {
            // Clicking anywhere in a window raises it above the other windows.
            Entity root = WidgetTree.GetRoot(ev.Widget);
            if (root.IsAlive() && root.Has<UiVisualizerComponent>() && root.Has<WidgetRootComponent>())
                root.Get<WidgetRootComponent>().Layer = _nextLayer++;
        }
    }
}
