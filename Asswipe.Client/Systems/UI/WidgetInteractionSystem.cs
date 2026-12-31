using System.Numerics;
using Arch.Core.Extensions;
using Asswipe.Client.Components.UI;
using Asswipe.Client.Context;
using Asswipe.Client.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.UI;

/// <summary>
/// Hit-tests widgets with <see cref="WidgetInteractableComponent"/> against the GLFW cursor and drives
/// hover / press / click / focus / drag state. Topmost wins: later roots (higher layer) and deeper/later
/// children are drawn on top, so the last hit in draw order is the target.
///
/// Raises <see cref="WidgetClickedEvent"/> for widgets with <see cref="WidgetClickActionComponent"/>, and sets
/// <see cref="Input.IsMouseCapturedByUi"/> so gameplay systems can ignore clicks that landed on the UI.
/// </summary>
public sealed class WidgetInteractionSystem : EntitySystem
{
    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -90; // after WidgetLayoutSystem

    private readonly QueryDescription _interactableQuery = new QueryDescription()
        .WithAll<WidgetInteractableComponent>();

    private readonly List<Entity> _roots = new();

    private Entity _hovered = Entity.Null;
    private Entity _pressed = Entity.Null;
    private Entity _focused = Entity.Null;
    private bool _dragMoved;

    public Entity HoveredWidget => _hovered;
    public Entity FocusedWidget => _focused;

    public override void Update(float deltaTime)
    {
        // Reset per-frame state
        Core.World.Query(in _interactableQuery, (ref WidgetInteractableComponent interactable) =>
        {
            interactable.IsHovered = false;
            interactable.Clicked = false;
        });

        // Locked/raw cursor (mouse look): the UI is not pointable.
        if (Input.CursorMode == EngineCursorMode.Raw)
        {
            ReleasePress();
            _hovered = Entity.Null;
            Input.IsMouseCapturedByUi = false;
            return;
        }

        Vector2 mouse = Input.MousePosition;

        // 1. Hit-test in draw order; keep the last (topmost) enabled interactable under the cursor.
        _hovered = Entity.Null;
        bool blocksInput = false;
        WidgetTree.CollectRoots(Core.World, _roots);
        foreach (var root in _roots)
            if (PointOn(root, mouse) is { } at) HitTest(root, at, ref blocksInput);

        if (_hovered != Entity.Null)
            _hovered.Get<WidgetInteractableComponent>().IsHovered = true;

        // 2. Press
        if (Input.IsMouseButtonPressed(MouseButton.Left))
        {
            SetFocus(_hovered);

            if (_hovered != Entity.Null)
            {
                _pressed = _hovered;
                _pressed.Get<WidgetInteractableComponent>().IsPressed = true;
                _dragMoved = false;
            }
        }

        // 3. Drag while held
        if (_pressed != Entity.Null && _pressed.IsAlive() && Input.IsMouseButtonDown(MouseButton.Left))
            UpdateDrag(_pressed);

        // 4. Release -> click
        if (Input.IsMouseButtonReleased(MouseButton.Left) && _pressed != Entity.Null)
        {
            Entity released = _pressed;
            bool wasDrag = _dragMoved;
            ReleasePress();

            if (released.IsAlive() && released == _hovered && !wasDrag)
                Click(released);
        }

        if (_pressed != Entity.Null && !_pressed.IsAlive())
            _pressed = Entity.Null;

        if (_focused != Entity.Null && !_focused.IsAlive())
            _focused = Entity.Null;

        Input.IsMouseCapturedByUi = (_hovered != Entity.Null && blocksInput) || _pressed != Entity.Null;
    }

    /// <summary>The mouse in a root's own pixels, or null when it can't be on it.</summary>
    private static Vector2? PointOn(Entity root, Vector2 mouse)
    {
        if (!root.Has<WorldPanelComponent>()) return mouse;
        var panel = root.Get<WorldPanelComponent>();
        var eye = RenderFrameContext.Eye;
        if (!panel.Clickable || !WorldPanels.Seen(in panel, in eye)) return null;
        var place = WorldPanels.Place(in panel, in eye, RenderFrameContext.ViewFromEye.ToFloat());
        return WorldPanels.PixelAt(in place, mouse, new Vector2(Input.FramebufferSize.X, Input.FramebufferSize.Y));
    }

    private void HitTest(Entity widget, Vector2 mouse, ref bool blocksInput)
    {
        if (!WidgetTree.IsVisible(widget)) return;

        var rect = widget.Get<WidgetRectComponent>();

        if (widget.Has<WidgetInteractableComponent>())
        {
            var interactable = widget.Get<WidgetInteractableComponent>();
            if (interactable.Enabled && rect.Contains(mouse))
            {
                _hovered = widget;
                blocksInput = interactable.BlocksInput;
            }
        }

        foreach (var child in widget.Get<WidgetComponent>().Children)
            HitTest(child, mouse, ref blocksInput);
    }

    private void UpdateDrag(Entity pressed)
    {
        if (!pressed.Has<WidgetDraggableComponent>()) return;

        Vector2 delta = Input.MouseDelta;
        if (delta == Vector2.Zero) return;

        ref var draggable = ref pressed.Get<WidgetDraggableComponent>();
        Entity target = draggable.MoveRoot ? WidgetTree.GetRoot(pressed) : pressed;

        // Layout-managed widgets are positioned by their parent; dragging them would be overwritten.
        if (WidgetTree.IsLayoutManaged(target)) return;

        draggable.IsDragging = true;
        _dragMoved = true;
        target.Get<WidgetRectComponent>().Position += delta;
    }

    private void Click(Entity widget)
    {
        widget.Get<WidgetInteractableComponent>().Clicked = true;

        string action = widget.Has<WidgetClickActionComponent>() ? widget.Get<WidgetClickActionComponent>().Action : string.Empty;
        var ev = new WidgetClickedEvent(widget, action);
        EventBus.Send(ref ev);
    }

    private void ReleasePress()
    {
        if (_pressed != Entity.Null && _pressed.IsAlive())
        {
            _pressed.Get<WidgetInteractableComponent>().IsPressed = false;
            if (_pressed.Has<WidgetDraggableComponent>())
                _pressed.Get<WidgetDraggableComponent>().IsDragging = false;
        }

        _pressed = Entity.Null;
        _dragMoved = false;
    }

    /// <summary>Moves keyboard focus (Entity.Null clears it). Used by text fields and the console.</summary>
    public void Focus(Entity widget) => SetFocus(widget);

    /// <summary>
    /// Forgets hover/press/focus. Called when screens switch so no handle to a despawned widget survives
    /// and no half-finished press carries over to the next screen.
    /// </summary>
    public void ResetState()
    {
        ReleasePress();
        SetFocus(Entity.Null);
        _hovered = Entity.Null;
        Input.IsMouseCapturedByUi = false;
        Input.IsKeyboardCapturedByUi = false;
    }

    private void SetFocus(Entity widget)
    {
        if (_focused == widget) return;
        if (widget != Entity.Null && (!widget.IsAlive() || !widget.Has<WidgetInteractableComponent>())) widget = Entity.Null;

        if (_focused != Entity.Null && _focused.IsAlive() && _focused.Has<WidgetInteractableComponent>())
            _focused.Get<WidgetInteractableComponent>().IsFocused = false;

        _focused = widget;

        if (_focused != Entity.Null)
            _focused.Get<WidgetInteractableComponent>().IsFocused = true;
    }
}
