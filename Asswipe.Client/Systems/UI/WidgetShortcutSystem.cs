using Arch.Core.Extensions;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.UI.DevTools;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Silk.NET.Input;

namespace Asswipe.Client.Systems.UI;

/// <summary>Clicks a button when its keys are pressed (<see cref="WidgetShortcutComponent"/>). A field that is being typed in takes its value first.</summary>
public sealed class WidgetShortcutSystem : EntitySystem
{
    [Dependency] private WidgetInteractionSystem _interaction = default!;
    [Dependency] private DevConsoleSystem _console = default!;

    private static readonly QueryDescription Buttons = new QueryDescription().WithAll<WidgetShortcutComponent, WidgetClickActionComponent, WidgetComponent>();

    public override ExecutionPhase Phase => ExecutionPhase.PrePhysics;
    public override int Order => -84; // after WidgetTextInputSystem, which hands in a field that lost the focus

    private Entity _next = Entity.Null;

    public override void Update(float deltaTime)
    {
        if (_next != Entity.Null)
        {
            Click(_next);
            _next = Entity.Null;
        }
        if (_console.IsOpen) return;
        if (!Input.IsKeyDownRaw(Key.ControlLeft) && !Input.IsKeyDownRaw(Key.ControlRight)) return;
        if (Input.IsKeyDownRaw(Key.ShiftLeft) || Input.IsKeyDownRaw(Key.ShiftRight) || Input.IsKeyDownRaw(Key.AltLeft) || Input.IsKeyDownRaw(Key.AltRight)) return;

        var pressed = Entity.Null;
        Core.World.Query(in Buttons, (Entity widget, ref WidgetShortcutComponent shortcut) =>
        {
            if (Enum.TryParse<Key>(shortcut.Key, true, out var key) && Input.IsKeyPressedRaw(key) && OnScreen(widget)) pressed = widget;
        });
        if (pressed == Entity.Null) return;
        if (_interaction.FocusedWidget == Entity.Null) { Click(pressed); return; }
        _interaction.Focus(Entity.Null);
        _next = pressed;
    }

    private static bool OnScreen(Entity widget)
    {
        if (!widget.IsAlive()) return false;
        if (widget.Has<WidgetInteractableComponent>() && !widget.Get<WidgetInteractableComponent>().Enabled) return false;
        for (var at = widget; at != Entity.Null && at.IsAlive() && at.Has<WidgetComponent>(); at = at.Get<WidgetComponent>().Parent)
            if (!at.Get<WidgetComponent>().Visible) return false;
        return true;
    }

    private static void Click(Entity widget)
    {
        if (!OnScreen(widget)) return;
        var ev = new WidgetClickedEvent(widget, widget.Get<WidgetClickActionComponent>().Action);
        EventBus.Send(ref ev);
    }
}
